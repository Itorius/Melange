using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Ngspice;
using Melange.Simulation;
using Melange.Simulation.Process;
using Melange.Simulation.VerilogA;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Runs ngspice in batch mode in the run folder: <c>ngspice -b -r netlist.raw -o netlist.log netlist.cir</c>. A
/// <c>.spiceinit</c> next to the netlist, which ngspice reads instead of the user's, asks for binary results and for the syntax
/// of LTspice and PSpice, so a run does not depend on the machine. A circuit with digital nets is run by a command file instead, see
/// <see cref="NgspiceCommands"/>. Netlists with ngspice commands are refused, see
/// <see cref="NgspiceSafety"/>. Steps are runs of their own, see <see cref="NgspiceSteps"/>. Checked with ngspice 42, 45.2 and 47.
/// </summary>
public sealed partial class NgspiceBackend(HostEnvironment host, string? configuredPath = null, Func<IModelLibrary?>? library = null) : ISimulatorBackend
{
    public const string SimulatorId = "ngspice";
    public const string NetlistFileName = "netlist.cir";
    public const string RawFileName = "netlist.raw";
    public const string LogFileName = "netlist.log";

    /// <summary>The digital signals; only there when the circuit has digital nets.</summary>
    public const string DigitalFileName = "netlist.vcd";

    private const string CommandFileName = "netlist.control";

    private const string StartupFileName = ".spiceinit";

    // "s" of ltpsa is for PSpice; "a" applies it to the whole netlist and not only to included files.
    private const string Startup = "* Written by Melange for this run.\nset filetype=binary\nset ngbehavior=ltpsa\n";

    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(10);

    public NgspiceBackend()
        : this(HostEnvironment.Current)
    {
    }

    public string Id => SimulatorId;

    public string DisplayName => "ngspice";

    public INetlistDialect Dialect { get; } = new NgspiceDialect(library);

    public async Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken cancellationToken = default)
    {
        var found = NgspiceLocator.Find(host, configuredPath);
        return await Task.WhenAll(found.Select(async i => i with { Version = await VersionOfAsync(i.Executable, cancellationToken).ConfigureAwait(false) ?? i.Version })).ConfigureAwait(false);
    }

    public ISimulationRun CreateRun(SimulationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Run(request);
    }

    public bool CanReadResults(string path) => NgspiceRawReader.CanRead(path);

    /// <summary>The raw file, with the digital signals next to it and the measurements the netlist asks for.</summary>
    public Dataset OpenResults(ResultFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var raw = files.Raw.Count > 0 ? files.Raw[0] : throw new RawFormatException("The run wrote no results.");

        // Someone who opens a raw file by itself has its netlist next to it, when Melange made it.
        var source = new[] { files.Netlist, Path.ChangeExtension(raw, ".cir") }.FirstOrDefault(File.Exists);
        var netlist = source is null ? [] : File.ReadAllLines(source);
        var (sweep, savedFrom) = AxisOf(netlist);
        var steps = StepsOf(string.Join('\n', netlist));
        var dataset = NgspiceRawReader.Open(raw, sweep, steps is null ? null : steps.ParametersOf, savedFrom);
        var measurements = netlist
            .Where(l => l.StartsWith(NgspiceDialect.MeasurementComment, StringComparison.Ordinal))
            .Select(l => MeasurementDirective.Parse(l[NgspiceDialect.MeasurementComment.Length..]))
            .OfType<Measurement>()
            .ToList();
        var impedances = PortImpedancesOf(netlist);
        try
        {
            var plots = WithDigital(dataset.Plots, Path.ChangeExtension(raw, Path.GetExtension(DigitalFileName)), netlist, savedFrom);
            return measurements.Count == 0 && impedances.Count == 0 && ReferenceEquals(plots, dataset.Plots) ? dataset : new Dataset(dataset.Path, dataset.Title, plots, () => dataset.DataReads, dataset)
            {
                PortImpedances = impedances,
                Measurements = measurements.Count == 0 ? [] : [.. NgspiceMeasurements.Evaluate(plots, measurements)],
            };
        }
        catch
        {
            dataset.Dispose();
            throw;
        }
    }

    /// <summary>The plots, the first one with the digital signals of the run when it has some.</summary>
    private static IReadOnlyList<Plot> WithDigital(IReadOnlyList<Plot> plots, string vcd, IEnumerable<string> netlist, double savedFrom)
    {
        if (plots[0].Kind is not (AnalysisKind.OperatingPoint or AnalysisKind.Dc or AnalysisKind.Transient) || !File.Exists(vcd) || NgspiceCommands.NetsOf(netlist) is not { Count: > 0 } nets)
        {
            return plots;
        }

        try
        {
            return [NgspiceDigital.Add(plots[0], vcd, nets, savedFrom), .. plots.Skip(1)];
        }
        catch (RawFormatException)
        {
            // Cut short, so the run failed and says so. The vectors are still worth showing.
            return plots;
        }
    }

    /// <summary>What the raw file does not say about its x axis: what a DC sweep swept, and from which time a transient was saved.</summary>
    private static (string? Sweep, double SavedFrom) AxisOf(IReadOnlyCollection<string> netlist) =>
        (netlist.Select(l => SweepLine().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value,
        netlist.Where(l => l.StartsWith(".tran", StringComparison.OrdinalIgnoreCase)).Select(l => AnalysisDirective.Parse(l, out _, out _)).OfType<Tran>().FirstOrDefault()?.Start?.Value ?? 0);

    /// <summary>The impedances of the ports in the order of their numbers, which the raw file does not have; empty when they do not read.</summary>
    private static IReadOnlyList<double> PortImpedancesOf(IEnumerable<string> netlist)
    {
        var ports = netlist.Select(l => PortLine().Match(l)).Where(m => m.Success)
            .Select(m => (Number: int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture), Impedance: EngineeringNotation.TryParseNumber(m.Groups[2].Value, ScaleRules.Spice, out var z, out _) ? z : 0))
            .OrderBy(p => p.Number).ToList();
        return ports.Index().All(p => p.Item.Number == p.Index + 1 && p.Item.Impedance > 0) ? [.. ports.Select(p => p.Impedance)] : [];
    }

    [GeneratedRegex(@"\AV\S+ .* portnum (\d{1,4}) z0 (\S+)\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PortLine();

    /// <summary>The steps of a netlist, which someone may have changed since.</summary>
    private static NgspiceSteps? StepsOf(string netlist)
    {
        try
        {
            return NgspiceSteps.Parse(netlist);
        }
        catch (FormatException e)
        {
            throw new RawFormatException($"The netlist of these results cannot be read: {e.Message}", e);
        }
    }

    /// <summary>The number in <c>** ngspice-47 : Circuit level simulation program</c>; null when the program does not say.</summary>
    private static async Task<string?> VersionOfAsync(string executable, CancellationToken cancellationToken)
    {
        string? version = null;
        try
        {
            await ProcessRunner.RunAsync(executable, ["--version"], Path.GetTempPath(), line =>
            {
                version ??= VersionLine().Match(line.Text) is { Success: true } match ? match.Groups[1].Value : null;
                return ValueTask.CompletedTask;
            }, VersionTimeout, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // A program that does not start is found all the same; running it says what is wrong.
        }

        return version;
    }

    [GeneratedRegex(@"\bngspice-(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionLine();

    [GeneratedRegex(@"^\.dc\s+(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SweepLine();

    private sealed partial class Run(SimulationRequest request) : ISimulationRun
    {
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
            var log = Folder.File(LogFileName);
            var raw = Folder.File(RawFileName);
            var startedAt = DateTimeOffset.Now;

            // The caller's token and disposal (or leaving the loop early) both stop the simulator.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);

            // Outputs of an earlier run in a reused folder must not count as this run's.
            foreach (var stale in new[] { raw, log, Folder.File(DigitalFileName), Folder.File(CommandFileName) }.Where(File.Exists).Concat(Directory.EnumerateFiles(Folder.Path, StepFilePrefix + "*")).ToList())
            {
                File.Delete(stale);
            }

            File.WriteAllText(netlist, request.Netlist.Text, new UTF8Encoding(false));
            File.WriteAllText(Folder.File(StartupFileName), Startup + string.Concat(request.CompiledModels.Select((_, i) => $"osdi {CompiledModelName(i)}\n")), new UTF8Encoding(false));
            var refusal = request.Netlist.HasErrors ? "The netlist has errors; it was not simulated."
                : NgspiceSafety.Problem(request.Netlist.Text, [.. request.CodeBlocks.Select(c => c.Use.FileName)]) is { } problem ? $"The netlist {problem}. Melange does not run it."
                : NgspiceSafety.ProblemInFiles(request.Netlist.Text, Folder.Path);
            if (refusal is not null)
            {
                yield return Complete(new RunOutcome(RunStatus.Failed, null, TimeSpan.Zero, refusal), new ResultFiles(netlist, null, []), startedAt);
                yield break;
            }

            var tooOld = NgspiceVersions.Refusal(request.Installation.Version, request.Netlist.Text);
            if ((tooOld ?? CopyModels()) is { } unusable)
            {
                yield return new SimulationEvent.DiagnosticRaised(Diagnostic.Error(tooOld is null ? NgspiceCodes.CompiledModel : NgspiceCodes.VersionProblem, unusable));
                yield return Complete(new RunOutcome(RunStatus.Failed, null, TimeSpan.Zero, unusable), new ResultFiles(netlist, null, []), startedAt);
                yield break;
            }

            using var models = new TemporaryFiles(Folder.Path, [.. request.CompiledModels.Select((_, i) => Folder.File(CompiledModelName(i)))]);
            if (NgspiceVersions.ProblemWith(request.Installation.Version, request.Netlist.Text) is { } wrong)
            {
                yield return new SimulationEvent.DiagnosticRaised(wrong);
            }

            if (NgspiceSteps.Parse(request.Netlist.Text) is { } steps)
            {
                await foreach (var item in RunStepsAsync(steps, linked, startedAt).ConfigureAwait(false))
                {
                    yield return item;
                }

                yield break;
            }

            var arguments = ArgumentsFor(NetlistFileName, request.Netlist.Text, out var digital);

            // What does not go to the log, such as the last words of a code block.
            var said = new StringBuilder();

            // Output and the start event arrive on the runner's threads; a channel puts them in order.
            var events = Channel.CreateUnbounded<SimulationEvent>(new UnboundedChannelOptions { SingleReader = true });
            var process = Task.Run(async () =>
            {
                using var ended = new CancellationTokenSource();
                var following = request.Options.LiveResults ? FollowAsync(raw, events.Writer, ended.Token) : Task.CompletedTask;
                try
                {
                    return await ProcessRunner.RunAsync(
                        request.Installation.Executable,
                        arguments,
                        Folder.Path,
                        line =>
                        {
                            said.Append(line.Text).Append('\n');
                            return events.Writer.WriteAsync(new SimulationEvent.LogLine(line.Text, NgspiceLog.LevelOf(line.Text)), CancellationToken.None);
                        },
                        request.Options.Timeout,
                        pid => events.Writer.TryWrite(new SimulationEvent.Started(DateTimeOffset.Now, pid)),
                        linked.Token,
                        CodeErrorsTo(CodeErrorFile())).ConfigureAwait(false);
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
                // Leaving early (break, exception, disposal) must not leave ngspice running.
                if (result is null && failure is null)
                {
                    await linked.CancelAsync().ConfigureAwait(false);
                    await ((Task)process).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }

            var logText = NgspiceFiles.ReadText(log);
            var lines = (logText ?? "").ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
            var finished = result is { ExitCode: 0, TimedOut: false, Cancelled: false } && HasResults(NetlistFileName, lines, digital);
            foreach (var line in lines)
            {
                yield return new SimulationEvent.LogLine(line, NgspiceLog.LevelOf(line));
            }

            // A run that was stopped says nothing about the circuit.
            var isStopped = result is { TimedOut: true } or { Cancelled: true };
            var diagnostics = DiagnosticsIn($"{logText}\n{said}\n{NgspiceFiles.ReadText(CodeErrorFile())}", finished || isStopped);
            foreach (var diagnostic in diagnostics)
            {
                yield return new SimulationEvent.DiagnosticRaised(diagnostic);
            }

            var outcome = result switch
            {
                null => new RunOutcome(RunStatus.Failed, null, DateTimeOffset.Now - startedAt, $"ngspice could not be started: {failure?.Message}"),
                { TimedOut: true } => new RunOutcome(RunStatus.TimedOut, null, result.Duration, $"ngspice did not finish within {request.Options.Timeout}."),
                { Cancelled: true } => new RunOutcome(RunStatus.Cancelled, null, result.Duration, "The run was cancelled."),
                _ when finished => new RunOutcome(RunStatus.Succeeded, 0, result.Duration),
                _ => new RunOutcome(RunStatus.Failed, result.ExitCode, result.Duration, diagnostics.FirstOrDefault(d => d.IsError)?.Message ?? WithoutResults(result.ExitCode, request)),
            };
            yield return Complete(outcome, new ResultFiles(netlist, logText is null ? null : log, File.Exists(raw) ? [raw] : []), startedAt);
        }

        /// <summary>
        /// How to run a netlist in the run folder. One with digital nets gets a command file, as only that has ngspice write their signals; any other one is
        /// run as it is.
        /// </summary>
        private string[] ArgumentsFor(string netlist, string text, out bool digital)
        {
            string With(string file) => Path.ChangeExtension(netlist, Path.GetExtension(file));
            var nets = NgspiceCommands.NetsOf(text.ReplaceLineEndings("\n").Split('\n'));
            digital = nets.Count > 0;
            if (!digital)
            {
                return ["-b", "-r", With(RawFileName), "-o", With(LogFileName), netlist];
            }

            File.WriteAllText(Folder.File(With(CommandFileName)), NgspiceCommands.Text(netlist, With(RawFileName), With(DigitalFileName), nets), new UTF8Encoding(false));
            return ["-b", "-o", With(LogFileName), With(CommandFileName)];
        }

        /// <summary>Whether a run that ended with code 0 went well: with a command file the code is 0 also when the circuit failed.</summary>
        private bool HasResults(string netlist, IReadOnlyCollection<string> log, bool digital)
        {
            string With(string file) => Folder.File(Path.ChangeExtension(netlist, Path.GetExtension(file)));
            return File.Exists(With(RawFileName)) && !log.Any(l => NgspiceLog.LevelOf(l) == LogLevel.Error) && (!digital || (File.Exists(With(DigitalFileName)) && NgspiceCommands.HasFinished(log)));
        }

        /// <summary>Where the code of a block says why it ended ngspice (melange_host.h).</summary>
        private string CodeErrorFile(int step = 0) => Folder.File(string.Create(CultureInfo.InvariantCulture, $"{CodeBlockUses.ModelPrefix}error{step}.txt"));

        private Dictionary<string, string>? CodeErrorsTo(string file) =>
            request.CodeBlocks.Count == 0 ? null : new() { ["MELANGE_CODE_ERROR"] = Path.GetFileName(file) };

        private static string WithoutResults(int? exitCode, SimulationRequest request) =>
            request.CodeBlocks.Count > 0 && exitCode is (139 or 134 or 136 or AccessViolation or StackOverflow)
                ? $"ngspice crashed, most likely in the code of a code block: {string.Join(", ", request.CodeBlocks.Select(c => $"{c.Use.Designator} ({c.Use.Block.File})"))}."
            : exitCode == 0 ? "ngspice ended before the run was complete." : $"ngspice exited with code {exitCode} and wrote no results.";

        private const int AccessViolation = unchecked((int)0xC0000005);
        private const int StackOverflow = unchecked((int)0xC00000FD);

        private static string CompiledModelName(int index) => $"model{(index + 1).ToString(CultureInfo.InvariantCulture)}{OsdiFile.Extension}";

        /// <summary>
        /// Puts the compiled models next to the netlist, as ngspice takes no quotes around a path with spaces. Says what is wrong with one that this ngspice
        /// cannot load; null when all are fine.
        /// </summary>
        private string? CopyModels()
        {
            foreach (var (i, path) in request.CompiledModels.Index())
            {
                try
                {
                    var content = File.ReadAllBytes(path);
                    if (NgspiceVersions.ProblemWithOsdi(request.Installation.Version, OsdiFile.Read(content).Version) is { } problem)
                    {
                        return $"The Verilog-A model {problem}.";
                    }

                    File.WriteAllBytes(Folder.File(CompiledModelName(i)), content);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return $"The compiled model {path} could not be used: {e.Message}";
                }
            }

            // Each block gets a library of its own, as ngspice opens a file only once, and beside it what it has to know (melange_host.h).
            foreach (var (use, path) in request.CodeBlocks)
            {
                try
                {
                    File.Copy(path, Folder.File(use.FileName), overwrite: true);
                    File.WriteAllLines(Folder.File(use.FileName + ".txt"), [use.Designator, .. use.Values.Select(v => v ?? "")], new UTF8Encoding(false));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return $"The code block {use.Designator} could not be used: {e.Message}";
                }
            }

            return null;
        }

        private IReadOnlyList<Diagnostic> DiagnosticsIn(string log, bool succeeded) => NgspiceLog.Diagnostics(log, NetlistFileName, request.Netlist.SourceMap, succeeded, [.. request.CodeBlocks.Select(c => c.Use)]);

        /// <summary>Files that are only there during the run: native code does not stay in a project.</summary>
        private sealed class TemporaryFiles(string folder, IReadOnlyList<string> models) : IDisposable
        {
            public void Dispose()
            {
                // Code blocks make copies of themselves.
                foreach (var path in models.Concat(Directory.Exists(folder) ? Directory.EnumerateFiles(folder, CodeBlockUses.ModelPrefix + "*").ToList() : []))
                {
                    NgspiceFiles.Delete(path);
                }
            }
        }

        /// <summary>Reports what ngspice has written so far, until <paramref name="ended"/>.</summary>
        private Task FollowAsync(string raw, ChannelWriter<SimulationEvent> events, CancellationToken ended)
        {
            var netlist = request.Netlist.Text.ReplaceLineEndings("\n").Split('\n');
            var (sweep, savedFrom) = AxisOf(netlist);
            return LiveFollower.FollowAsync(
                new NgspiceLiveDigital(new NgspiceLiveReader(raw, sweep, savedFrom, request.Options.LiveMaxBytes), NgspiceCommands.NetsOf(netlist)), raw, request, events,
                plot => new SimulationEvent.Progress(request.Options.Extent?.FractionOf(plot), null), ended);
        }

        private SimulationEvent.Completed Complete(RunOutcome outcome, ResultFiles files, DateTimeOffset startedAt)
        {
            Folder.WriteRunInfo(request, startedAt, outcome, files);
            return new SimulationEvent.Completed(outcome, files);
        }
    }
}
