using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Melange.Netlist;
using Melange.Simulation;
using Melange.Simulation.Process;

namespace Melange.Simulators.LTspice;

/// <summary>
/// Runs LTspice in batch mode: <c>LTspice -b netlist.net</c> in the run folder, which writes
/// <c>netlist.raw</c> (and <c>netlist.op.raw</c>) and <c>netlist.log</c> next to the netlist.
/// Exit code 0 means success; netlist errors exit with 1 and are reported in the log as
/// <c>netlist.net(line): message</c>. Confirmed with LTspice 26.2.1 on Windows.
/// </summary>
public sealed class LTspiceBackend(HostEnvironment host, string? configuredPath = null) : ISimulatorBackend
{
    public const string SimulatorId = "ltspice";
    public const string NetlistFileName = "netlist.net";

    public LTspiceBackend()
        : this(HostEnvironment.Current)
    {
    }

    public string Id => SimulatorId;

    public string DisplayName => "LTspice";

    public INetlistDialect Dialect { get; } = new LTspiceDialect();

    public Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(LTspiceLocator.Find(host, configuredPath));

    public ISimulationRun CreateRun(SimulationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Run(request);
    }

    private sealed class Run(SimulationRequest request) : ISimulationRun
    {
        private int _started;

        public RunFolder Folder => request.Folder;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async IAsyncEnumerable<SimulationEvent> RunAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
            {
                throw new InvalidOperationException("A run can only be started once.");
            }

            var netlist = Folder.File(NetlistFileName);
            var log = Path.ChangeExtension(netlist, ".log");
            var startedAt = DateTimeOffset.Now;

            if (request.Netlist.HasErrors)
            {
                var refused = new RunOutcome(RunStatus.Failed, null, TimeSpan.Zero, "The netlist has errors; it was not simulated.");
                yield return Complete(refused, new ResultFiles(netlist, null, []), startedAt);
                yield break;
            }

            await File.WriteAllTextAsync(netlist, request.Netlist.Text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

            // Output and the start event arrive on the runner's threads; a channel puts them in order.
            var events = Channel.CreateUnbounded<SimulationEvent>(new UnboundedChannelOptions { SingleReader = true });
            var process = Task.Run(async () =>
            {
                try
                {
                    return await ProcessRunner.RunAsync(
                        request.Installation.Executable,
                        ["-b", netlist],
                        Folder.Path,
                        line => events.Writer.WriteAsync(new SimulationEvent.LogLine(line.Text, line.IsError ? LogLevel.Error : LTspiceLog.LevelOf(line.Text)), CancellationToken.None),
                        request.Options.Timeout,
                        pid => events.Writer.TryWrite(new SimulationEvent.Started(DateTimeOffset.Now, pid)),
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    events.Writer.TryComplete();
                }
            }, CancellationToken.None);

            await foreach (var item in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                yield return item;
            }

            var result = await process.ConfigureAwait(false);

            var logText = File.Exists(log) ? LTspiceLog.ReadText(log) : null;
            if (logText is not null)
            {
                foreach (var line in logText.ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0))
                {
                    yield return new SimulationEvent.LogLine(line, LTspiceLog.LevelOf(line));
                }

                foreach (var diagnostic in LTspiceLog.Diagnostics(logText, NetlistFileName, request.Netlist.SourceMap))
                {
                    yield return new SimulationEvent.DiagnosticRaised(diagnostic);
                }
            }

            var raw = new[] { ".raw", ".op.raw" }
                .Select(extension => Path.ChangeExtension(netlist, null) + extension)
                .Where(File.Exists)
                .ToList();
            var files = new ResultFiles(netlist, logText is null ? null : log, raw);

            var outcome = result switch
            {
                { TimedOut: true } => new RunOutcome(RunStatus.TimedOut, null, result.Duration, $"LTspice did not finish within {request.Options.Timeout}."),
                { Cancelled: true } => new RunOutcome(RunStatus.Cancelled, null, result.Duration, "The run was cancelled."),
                { ExitCode: 0 } when raw.Count > 0 => new RunOutcome(RunStatus.Succeeded, 0, result.Duration),
                _ => new RunOutcome(RunStatus.Failed, result.ExitCode, result.Duration, FirstError(logText) ?? $"LTspice exited with code {result.ExitCode} and wrote no results."),
            };

            yield return Complete(outcome, files, startedAt);
        }

        private SimulationEvent.Completed Complete(RunOutcome outcome, ResultFiles files, DateTimeOffset startedAt)
        {
            Folder.WriteRunInfo(request, startedAt, outcome, files);
            return new SimulationEvent.Completed(outcome, files);
        }

        private static string? FirstError(string? log) =>
            log?.ReplaceLineEndings("\n").Split('\n').FirstOrDefault(l => LTspiceLog.LevelOf(l) == LogLevel.Error)?.Trim();
    }
}
