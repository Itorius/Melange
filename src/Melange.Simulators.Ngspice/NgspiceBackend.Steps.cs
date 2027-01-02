using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Melange.Core.Diagnostics;
using Melange.Results.Ngspice;
using Melange.Simulation;
using Melange.Simulation.Process;

namespace Melange.Simulators.Ngspice;

public sealed partial class NgspiceBackend
{
    /// <summary>Files of single steps. They become one result file and one log, except the netlist of a step that failed.</summary>
    private const string StepFilePrefix = "netlist.step";

    /// <summary>How many steps run at the same time: one core stays free for Melange.</summary>
    private static readonly int StepsAtOnce = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

    private static readonly string DigitalExtension = Path.GetExtension(DigitalFileName);

    private sealed partial class Run
    {
        private enum StepStatus
        {
            Succeeded,
            Failed,
            Stopped,
        }

        private sealed record StepResult(StepStatus Status, int? ExitCode, string? Log, string Output)
        {
            /// <summary>All that it said.</summary>
            public string Said => Log + "\n" + Output;
        }

        /// <summary>
        /// Runs every step, several at a time. The results of those that finish go into one raw file, in order; ngspice itself
        /// puts plots after each other like this. A step that fails does not keep the others from running.
        /// </summary>
        private async IAsyncEnumerable<SimulationEvent> RunStepsAsync(NgspiceSteps steps, CancellationTokenSource stop, DateTimeOffset startedAt)
        {
            var clock = Stopwatch.StartNew();
            var results = new ConcurrentDictionary<int, StepResult>();
            var events = Channel.CreateUnbounded<SimulationEvent>(new UnboundedChannelOptions { SingleReader = true });
            var hasStarted = 0;
            var isTimedOut = false;
            Exception? failure = null;
            var lines = request.Netlist.Text.ReplaceLineEndings("\n").Split('\n');
            var (sweep, savedFrom) = AxisOf(lines);
            var live = new NgspiceLiveSteps(step => StepFile(step, ".raw"), steps.ParametersOf, sweep, savedFrom, request.Options.LiveMaxBytes);
            var parts = new double[steps.Count];
            var work = Task.Run(async () =>
            {
                using var ended = new CancellationTokenSource();
                var following = request.Options.LiveResults
                    ? LiveFollower.FollowAsync(new NgspiceLiveDigital(live, NgspiceCommands.NetsOf(lines)), Folder.File(RawFileName), request, events.Writer, _ => ProgressWithParts(), ended.Token)
                    : Task.CompletedTask;
                try
                {
                    await Parallel.ForEachAsync(
                        Enumerable.Range(0, steps.Count),
                        new ParallelOptions { MaxDegreeOfParallelism = StepsAtOnce, CancellationToken = stop.Token },
                        async (step, _) =>
                        {
                            live.Start(step);
                            var result = await RunStepAsync(step).ConfigureAwait(false);
                            live.End(step);
                            results[step] = result;
                            events.Writer.TryWrite(Progress());
                        }).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Cancelled, out of time, or ngspice does not start; which one is known below.
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    failure = e;
                }
                finally
                {
                    // Nothing may read the files of the steps or report live data once the run is over.
                    await ended.CancelAsync().ConfigureAwait(false);
                    await following.ConfigureAwait(false);
                    events.Writer.TryComplete();
                }
            }, CancellationToken.None);
            _process = work;

            var isRead = false;
            try
            {
                await foreach (var item in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    yield return item;
                }

                await work.ConfigureAwait(false);
                isRead = true;
            }
            finally
            {
                if (!isRead)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                    await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }

            var isCancelled = !isTimedOut && failure is null && stop.IsCancellationRequested && results.Count(r => r.Value.Status != StepStatus.Stopped) < steps.Count;
            var (netlist, raw, log) = (Folder.File(NetlistFileName), Folder.File(RawFileName), Folder.File(LogFileName));
            var succeeded = results.Where(r => r.Value.Status == StepStatus.Succeeded).Select(r => r.Key).Order().ToList();
            var failed = results.Where(r => r.Value.Status == StepStatus.Failed).Select(r => r.Key).Order().ToList();
            var problem = failure is null ? null : $"ngspice could not be started: {failure.Message}";
            try
            {
                Collect(steps, results, succeeded, raw, log);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem ??= $"The results of the steps could not be put together: {e.Message}";
                NgspiceFiles.Delete(raw);
            }

            // The log of a run that went well says the same for every step; the file has all of it.
            foreach (var step in succeeded.Take(1).Concat(failed.Take(1)))
            {
                yield return new SimulationEvent.LogLine($"{steps.NameOf(step)}:", LogLevel.Info);
                foreach (var line in LinesOf(results[step].Output).Concat(LinesOf(results[step].Log)))
                {
                    yield return new SimulationEvent.LogLine(line, NgspiceLog.LevelOf(line));
                }
            }

            foreach (var step in failed.Skip(1))
            {
                yield return new SimulationEvent.LogLine($"{steps.NameOf(step)} failed.", LogLevel.Error);
            }

            foreach (var diagnostic in DiagnosticsOf(steps, results))
            {
                yield return new SimulationEvent.DiagnosticRaised(diagnostic);
            }

            var time = clock.Elapsed;
            var done = string.Create(CultureInfo.InvariantCulture, $"{succeeded.Count} of {steps.Count} steps finished");
            var outcome =
                problem is not null ? new RunOutcome(RunStatus.Failed, null, time, problem) :
                isTimedOut ? new RunOutcome(RunStatus.TimedOut, null, time, $"ngspice did not finish within {request.Options.Timeout}; {done}.") :
                isCancelled ? new RunOutcome(RunStatus.Cancelled, null, time, $"The run was cancelled; {done}.") :
                failed.Count > 0 ? new RunOutcome(RunStatus.Failed, results[failed[0]].ExitCode, time, FailureOf(steps, failed, results)) :
                new RunOutcome(RunStatus.Succeeded, 0, time);
            yield return Complete(outcome, new ResultFiles(netlist, File.Exists(log) ? log : null, File.Exists(raw) ? [raw] : []), startedAt);

            SimulationEvent.Progress ProgressWithParts()
            {
                if (request.Options.Extent is { } extent)
                {
                    foreach (var (step, plot) in live.Unfinished)
                    {
                        Volatile.Write(ref parts[step], (extent with { Steps = 1 }).FractionOf(plot) ?? 0);
                    }
                }

                return Progress();
            }

            // The steps that ended, and what the others have done.
            SimulationEvent.Progress Progress()
            {
                var done = Enumerable.Range(0, steps.Count).Sum(s => results.ContainsKey(s) ? 1 : Volatile.Read(ref parts[s]));
                return new SimulationEvent.Progress(done / steps.Count, string.Create(CultureInfo.InvariantCulture, $"{results.Count} of {steps.Count} runs"));
            }

            async Task<StepResult> RunStepAsync(int step)
            {
                var left = request.Options.Timeout is { } limit && limit >= TimeSpan.Zero ? limit - clock.Elapsed : (TimeSpan?)null;
                if (left <= TimeSpan.Zero)
                {
                    await TimeOutAsync().ConfigureAwait(false);
                    return new StepResult(StepStatus.Stopped, null, null, "");
                }

                var output = new StringBuilder();
                var text = steps.NetlistOf(step);
                var netlist = Path.GetFileName(StepFile(step, ".cir"));
                File.WriteAllText(StepFile(step, ".cir"), text, new UTF8Encoding(false));
                var arguments = ArgumentsFor(netlist, text, out var digital);
                var result = await ProcessRunner.RunAsync(
                    request.Installation.Executable,
                    arguments,
                    Folder.Path,
                    line =>
                    {
                        output.Append(line.Text).Append('\n');
                        return ValueTask.CompletedTask;
                    },
                    left,
                    pid =>
                    {
                        if (Interlocked.Exchange(ref hasStarted, 1) == 0)
                        {
                            events.Writer.TryWrite(new SimulationEvent.Started(DateTimeOffset.Now, pid));
                        }
                    },
                    stop.Token,
                    CodeErrorsTo(CodeErrorFile(step))).ConfigureAwait(false);
                var logText = NgspiceFiles.ReadText(StepFile(step, ".log"));
                if (result.TimedOut)
                {
                    await TimeOutAsync().ConfigureAwait(false);
                }

                return new StepResult(
                    result.TimedOut || result.Cancelled ? StepStatus.Stopped
                    : result.ExitCode == 0 && HasResults(netlist, [.. LinesOf(logText)], digital) ? StepStatus.Succeeded
                    : StepStatus.Failed,
                    result.ExitCode,
                    logText,
                    $"{output}\n{NgspiceFiles.ReadText(CodeErrorFile(step))}");
            }

            async Task TimeOutAsync()
            {
                isTimedOut = true;
                await stop.CancelAsync().ConfigureAwait(false);
            }
        }

        private string StepFile(int step, string extension) => Folder.File(string.Create(CultureInfo.InvariantCulture, $"{StepFilePrefix}{step + 1}{extension}"));

        /// <summary>Makes one raw file, one of the digital signals and one log of those of the steps.</summary>
        private void Collect(NgspiceSteps steps, IReadOnlyDictionary<int, StepResult> results, List<int> succeeded, string raw, string log)
        {
            if (succeeded.Count > 0)
            {
                using var all = new FileStream(raw, FileMode.Create, FileAccess.Write);
                foreach (var step in succeeded)
                {
                    using (var one = new FileStream(StepFile(step, ".raw"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        one.CopyTo(all);
                    }

                    // Now, so that they do not take the space twice.
                    NgspiceFiles.Delete(StepFile(step, ".raw"));
                }
            }

            var withDigital = succeeded.Where(s => File.Exists(StepFile(s, DigitalExtension))).ToList();
            if (withDigital.Count > 0)
            {
                using var all = new FileStream(Folder.File(DigitalFileName), FileMode.Create, FileAccess.Write);
                foreach (var step in withDigital)
                {
                    all.Write(Encoding.ASCII.GetBytes(NgspiceDigital.HeaderOf(step)));
                    using (var one = new FileStream(StepFile(step, DigitalExtension), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        one.CopyTo(all);
                    }

                    NgspiceFiles.Delete(StepFile(step, DigitalExtension));
                }
            }

            using (var writer = new StreamWriter(log, append: false, new UTF8Encoding(false)) { NewLine = "\n" })
            {
                foreach (var (step, result) in results.OrderBy(r => r.Key))
                {
                    writer.WriteLine($"* {steps.NameOf(step)}{(result.Status == StepStatus.Succeeded ? "" : result.Status == StepStatus.Failed ? " failed" : " was stopped")}");
                    foreach (var line in LinesOf(result.Output).Concat(LinesOf(result.Log)))
                    {
                        writer.WriteLine(line);
                    }

                    writer.WriteLine();
                }
            }

            for (var step = 0; step < steps.Count; step++)
            {
                NgspiceFiles.Delete(StepFile(step, ".raw"));
                NgspiceFiles.Delete(StepFile(step, ".log"));
                NgspiceFiles.Delete(StepFile(step, DigitalExtension));
                NgspiceFiles.Delete(StepFile(step, Path.GetExtension(CommandFileName)));
                if (results.GetValueOrDefault(step)?.Status != StepStatus.Failed)
                {
                    NgspiceFiles.Delete(StepFile(step, ".cir"));
                }
            }
        }

        /// <summary>The errors and warnings of all steps, each once, with the steps it is about when those are not all.</summary>
        private List<Diagnostic> DiagnosticsOf(NgspiceSteps steps, IReadOnlyDictionary<int, StepResult> results) =>
            [.. results.OrderBy(r => r.Key)
                .SelectMany(r => DiagnosticsIn(r.Value.Said, r.Value.Status != StepStatus.Failed).Select(d => (Step: r.Key, Diagnostic: d)))
                .GroupBy(d => (d.Diagnostic.Code, d.Diagnostic.Message))
                .Select(g => g.Count() == results.Count ? g.First().Diagnostic
                    : g.First().Diagnostic with { Message = $"{g.First().Diagnostic.Message} ({Listed(steps, [.. g.Select(d => d.Step)])})" })];

        private string FailureOf(NgspiceSteps steps, List<int> failed, IReadOnlyDictionary<int, StepResult> results)
        {
            var reason = failed.Select(s => results[s].Said)
                .SelectMany(l => DiagnosticsIn(l, succeeded: false))
                .FirstOrDefault(d => d.IsError)?.Message ?? WithoutResults(results[failed[0]].ExitCode, request);
            return failed.Count == steps.Count ? reason
                : string.Create(CultureInfo.InvariantCulture, $"{failed.Count} of {steps.Count} steps failed, {Listed(steps, failed)}. {reason}");
        }

        /// <summary><c>step 3 (R=0)</c>, or <c>steps 3 (R=0), 4 (R=1)</c>.</summary>
        private static string Listed(NgspiceSteps steps, List<int> which)
        {
            const int Most = 5;
            var names = which.Take(Most).Select(s => steps.NameOf(s)["step ".Length..]);
            return (which.Count == 1 ? "step " : "steps ") + string.Join(", ", names) + (which.Count > Most ? string.Create(CultureInfo.InvariantCulture, $" and {which.Count - Most} more") : "");
        }

        private static IEnumerable<string> LinesOf(string? log) => (log ?? "").ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0);
    }
}
