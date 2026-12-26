using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.LTspice;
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

    public bool CanReadResults(string path) => LTspiceRawReader.CanRead(path);

    /// <summary>The main <c>.raw</c> file, with step values from the log when the run was stepped.</summary>
    public Dataset OpenResults(ResultFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var raw = files.Raw.FirstOrDefault(f => !f.EndsWith(".op.raw", StringComparison.OrdinalIgnoreCase)) ?? files.Raw.FirstOrDefault()
            ?? throw new RawFormatException("The run wrote no results.");
        var dataset = LTspiceRawReader.Open(raw);
        try
        {
            return files.Log is { } log && File.Exists(log) ? LTspiceLogReader.WithStepParameters(dataset, LTspiceLogReader.Read(log)) : dataset;
        }
        catch
        {
            dataset.Dispose();
            throw;
        }
    }

    private sealed class Run(SimulationRequest request) : ISimulationRun
    {
        /// <summary>How often the raw file is looked at during a run.</summary>
        private static readonly TimeSpan LiveInterval = TimeSpan.FromMilliseconds(250);

        private readonly CancellationTokenSource _stop = new();
        private Task? _process;
        private int _started;

        public RunFolder Folder => request.Folder;

        /// <summary>Stops the simulator if it is still running and waits for it.</summary>
        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            if (_process is not null)
            {
                await _process.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            _stop.Dispose();
        }

        public async IAsyncEnumerable<SimulationEvent> RunAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
            {
                throw new InvalidOperationException("A run can only be started once.");
            }

            var netlist = Folder.File(NetlistFileName);
            var log = Path.ChangeExtension(netlist, ".log");
            var rawFiles = new[] { ".raw", ".op.raw" }.Select(extension => Path.ChangeExtension(netlist, null) + extension).ToList();
            var startedAt = DateTimeOffset.Now;

            // The caller's token and disposal (or leaving the loop early) both stop the simulator.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);

            // Outputs of an earlier run in a reused folder must not count as this run's.
            foreach (var stale in rawFiles.Append(log).Where(File.Exists))
            {
                File.Delete(stale);
            }

            File.WriteAllText(netlist, request.Netlist.Text, new UTF8Encoding(false));
            if (request.Netlist.HasErrors)
            {
                var refused = new RunOutcome(RunStatus.Failed, null, TimeSpan.Zero, "The netlist has errors; it was not simulated.");
                yield return Complete(refused, new ResultFiles(netlist, null, []), startedAt);
                yield break;
            }

            // Output and the start event arrive on the runner's threads; a channel puts them in order.
            var events = Channel.CreateUnbounded<SimulationEvent>(new UnboundedChannelOptions { SingleReader = true });
            var process = Task.Run(async () =>
            {
                using var ended = new CancellationTokenSource();
                var following = request.Options.LiveResults ? FollowAsync(rawFiles[0], events.Writer, ended.Token) : Task.CompletedTask;
                try
                {
                    return await ProcessRunner.RunAsync(
                        request.Installation.Executable,
                        ["-b", netlist],
                        Folder.Path,
                        line => events.Writer.WriteAsync(new SimulationEvent.LogLine(line.Text, line.IsError ? LogLevel.Error : LTspiceLog.LevelOf(line.Text)), CancellationToken.None),
                        request.Options.Timeout,
                        pid => events.Writer.TryWrite(new SimulationEvent.Started(DateTimeOffset.Now, pid)),
                        linked.Token).ConfigureAwait(false);
                }
                finally
                {
                    // Nothing may read the raw file or report live data once the run is over.
                    await ended.CancelAsync().ConfigureAwait(false);
                    await following.ConfigureAwait(false);
                    events.Writer.TryComplete();
                }
            }, CancellationToken.None);
            _process = process;

            ProcessResult? result = null;
            Exception? failure = null;
            try
            {
                await foreach (var item in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    yield return item;
                }

                try
                {
                    result = await process.ConfigureAwait(false);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    // For example the program was removed since it was detected.
                    failure = e;
                }
            }
            finally
            {
                // Leaving early (break, exception, disposal) must not leave LTspice running.
                if (result is null && failure is null)
                {
                    await linked.CancelAsync().ConfigureAwait(false);
                    await ((Task)process).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }

            var logText = File.Exists(log) ? LTspiceLog.ReadText(log) : null;
            var parsedLog = logText is null ? null : LTspiceLogReader.Parse(logText);
            if (logText is not null)
            {
                foreach (var line in logText.ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0))
                {
                    yield return new SimulationEvent.LogLine(line, LTspiceLog.LevelOf(line, parsedLog!.Finished));
                }

                foreach (var diagnostic in LTspiceLog.Diagnostics(logText, NetlistFileName, request.Netlist.SourceMap))
                {
                    yield return new SimulationEvent.DiagnosticRaised(diagnostic);
                }
            }

            var raw = rawFiles.Where(File.Exists).ToList();
            var files = new ResultFiles(netlist, logText is null ? null : log, raw);

            // LTspice can give up on a run ("time step too small") and still exit 0 with partial data.
            var aborted = parsedLog is not null && (parsedLog.Errors.Any() || !parsedLog.Finished);

            var outcome = result switch
            {
                null => new RunOutcome(RunStatus.Failed, null, DateTimeOffset.Now - startedAt, $"LTspice could not be started: {failure?.Message}"),
                { TimedOut: true } => new RunOutcome(RunStatus.TimedOut, null, result.Duration, $"LTspice did not finish within {request.Options.Timeout}."),
                { Cancelled: true } => new RunOutcome(RunStatus.Cancelled, null, result.Duration, "The run was cancelled."),
                { ExitCode: 0 } when raw.Count > 0 && !aborted => new RunOutcome(RunStatus.Succeeded, 0, result.Duration),
                _ => new RunOutcome(RunStatus.Failed, result.ExitCode, result.Duration, FirstError(logText) ?? $"LTspice exited with code {result.ExitCode} and wrote no results."),
            };

            yield return Complete(outcome, files, startedAt);
        }

        /// <summary>Reports what LTspice has written so far, until <paramref name="ended"/>.</summary>
        private async Task FollowAsync(string raw, ChannelWriter<SimulationEvent> events, CancellationToken ended)
        {
            var reader = new LTspiceLiveReader(raw)
            {
                // The tolerance runs are numbered; the values of other steps are only in the log, at the end.
                StepParameters = request.Netlist.Tolerance is null ? null : i => new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [ToleranceRuns.RunParameter] = i },
            };
            using var timer = new PeriodicTimer(LiveInterval);
            try
            {
                while (!reader.IsUnsupported && !reader.IsFull && await timer.WaitForNextTickAsync(ended).ConfigureAwait(false))
                {
                    if (reader.Poll(ended) && reader.Plot is { } plot)
                    {
                        var extent = request.Options.Extent;
                        events.TryWrite(new SimulationEvent.LiveData(raw, plot, request.Netlist, extent?.RangeOf(plot)));
                        events.TryWrite(new SimulationEvent.Progress(extent?.FractionOf(plot), null));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (reader.IsFull)
            {
                events.TryWrite(new SimulationEvent.Progress(null, null));
                events.TryWrite(new SimulationEvent.LogLine($"The plot stops following the run after {LTspiceLiveReader.DefaultMaxBytes >> 20} MB of results. All of them are shown when the run ends.", LogLevel.Info));
            }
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
