using System.Security.Cryptography;
using System.Text;
using Melange.Analysis;
using Melange.Application.Models;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Netlist;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.Application;

/// <summary>What a run produced.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Netlist">The netlist and the problems found making it.</param>
/// <param name="Folder">The run folder, or null when the netlist had errors and nothing ran.</param>
/// <param name="Files">The files the simulator wrote, or null when nothing ran.</param>
/// <param name="Dataset">
/// The results; of a run that was stopped or failed, what it had got to (<see cref="IsPartial"/>). Null when there are none
/// or they could not be read. Dispose it.
/// </param>
/// <param name="Diagnostics">Netlist problems and simulator errors, mapped to schematic objects where possible.</param>
public sealed record RunResult(
    RunOutcome Outcome,
    NetlistResult Netlist,
    RunFolder? Folder,
    ResultFiles? Files,
    Dataset? Dataset,
    IReadOnlyList<Diagnostic> Diagnostics)
{
    /// <summary>Whether the results stop before the end of the analysis.</summary>
    public bool IsPartial => Dataset is not null && !Outcome.Succeeded;
}

/// <summary>The simulators this build of Melange can drive, registered by the front end.</summary>
public sealed class SimulatorRegistry(IEnumerable<ISimulatorBackend> backends)
{
    private readonly IReadOnlyList<ISimulatorBackend> _backends = [.. backends];

    public IReadOnlyList<ISimulatorBackend> All => _backends;

    public ISimulatorBackend? Find(string id) =>
        _backends.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Runs a profile on a simulator (docs/architecture/05-simulators.md, "SimulationService"):
/// netlists the snapshot, creates the run folder, runs the backend, forwards its events, maps
/// simulator errors to schematic objects through the source map, and opens the results.
/// </summary>
/// <param name="netlists">Makes the netlists.</param>
/// <param name="time">Gives the time; the system's when null.</param>
/// <param name="models">Compiles Verilog-A models; null where circuits with them cannot run.</param>
/// <param name="code">Compiles code blocks; null where circuits with them cannot run.</param>
public sealed class SimulationService(NetlistService netlists, TimeProvider? time = null, VerilogAModels? models = null, CodeBlocks? code = null)
{
    public const string ResultsUnreadableCode = "results.unreadable";
    public const string NoProjectFolderCode = "run.no-project-folder";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The parts it knows.</summary>
    internal IComponentCatalog Catalog => netlists.Catalog;

    public async Task<RunResult> RunAsync(
        DocumentSession session,
        string profileName,
        ISimulatorBackend backend,
        SimulatorInstallation installation,
        SimulationRunOptions? options = null,
        Func<SimulationEvent, ValueTask>? onEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(installation);

        session.RereadCode();
        var (project, projectFolderOrNull) = session.Snapshot();
        var profile = project.FindProfile(profileName) ?? throw new ArgumentException($"The project has no profile named '{profileName}'.", nameof(profileName));
        return await RunAsync(project.Schematic, profile, $"{project.Name} - {profile.Name}", projectFolderOrNull, "runs", backend, installation, options, onEvent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a circuit that need not be the one that is open.</summary>
    /// <param name="schematic">The circuit.</param>
    /// <param name="profile">What to simulate.</param>
    /// <param name="title">The netlist's title.</param>
    /// <param name="projectFolderOrNull">The project folder; null for a project that was never saved, which cannot run.</param>
    /// <param name="kind">Where in <c>.melange</c> the run folder goes (see <see cref="RunFolder.Create"/>).</param>
    /// <param name="backend">The simulator.</param>
    /// <param name="installation">Where it is installed.</param>
    /// <param name="options">Limits of the run.</param>
    /// <param name="onEvent">Told what happens during the run.</param>
    /// <param name="cancellationToken">Stops the simulator.</param>
    internal async Task<RunResult> RunAsync(
        SchematicDocument schematic,
        SimulationProfile profile,
        string title,
        string? projectFolderOrNull,
        string kind,
        ISimulatorBackend backend,
        SimulatorInstallation installation,
        SimulationRunOptions? options,
        Func<SimulationEvent, ValueTask>? onEvent,
        CancellationToken cancellationToken)
    {
        var netlist = netlists.Netlist(schematic, profile, backend.Dialect, title);
        var diagnostics = new List<Diagnostic>(netlist.Diagnostics);

        if (netlist.HasErrors)
        {
            return new RunResult(new RunOutcome(RunStatus.Failed, null, TimeSpan.Zero, "The netlist has errors; nothing was simulated."), netlist, null, null, null, diagnostics);
        }

        if (projectFolderOrNull is not { } projectFolder)
        {
            diagnostics.Add(Diagnostic.Error(NoProjectFolderCode, "Save the project before running it: runs are kept in the project folder."));
            return new RunResult(new RunOutcome(RunStatus.Failed, null, TimeSpan.Zero, "The project has no folder."), netlist, null, null, null, diagnostics);
        }

        options ??= new SimulationRunOptions();
        IReadOnlyList<string> compiled = [];
        if (netlist.Artifact.VerilogA.Count > 0)
        {
            var prepared = await PrepareAsync(netlist.Artifact.VerilogA).ConfigureAwait(false);
            if (prepared.Problems.Count > 0)
            {
                return NotReady(prepared.Problems, prepared.IsCancelled);
            }

            compiled = prepared.Paths;
        }

        IReadOnlyList<(CodeBlockUse, string)> blocks = [];
        if (netlist.Artifact.CodeBlocks.Count > 0)
        {
            var prepared = await PrepareCodeAsync(netlist.Artifact.CodeBlocks).ConfigureAwait(false);
            if (prepared.Problems.Count > 0)
            {
                return NotReady(prepared.Problems, prepared.IsCancelled);
            }

            blocks = prepared.Built;
        }

        var folder = RunFolder.Create(projectFolder, profile.Name, backend.Id, _time.GetUtcNow(), kind);
        options = options with { SnapshotHash = options.SnapshotHash ?? Hash(netlist.Artifact.Text), Extent = options.Extent ?? ExtentOf(profile, netlist.Artifact.Tolerance) };
        var request = new SimulationRequest(installation, netlist.Artifact, folder, profile.Name, options) { CompiledModels = compiled, CodeBlocks = blocks };

        SimulationEvent.Completed? completed = null;
        await using (var run = backend.CreateRun(request))
        {
            await foreach (var item in run.RunAsync(cancellationToken).ConfigureAwait(false))
            {
                var forwarded = item;
                if (item is SimulationEvent.DiagnosticRaised raised)
                {
                    var mapped = MapToSchematic(raised.Diagnostic, netlist.Artifact.SourceMap);
                    diagnostics.Add(mapped);
                    forwarded = new SimulationEvent.DiagnosticRaised(mapped);
                }
                else if (item is SimulationEvent.Completed done)
                {
                    completed = done;
                }

                if (onEvent is not null)
                {
                    await onEvent(forwarded).ConfigureAwait(false);
                }
            }
        }

        if (completed is null)
        {
            throw new InvalidOperationException($"The {backend.DisplayName} run ended without reporting how it ended.");
        }

        Dataset? dataset = null;
        if (completed.Outcome.Succeeded)
        {
            try
            {
                dataset = backend.OpenResults(completed.Files);
            }
            catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(Diagnostic.Error(ResultsUnreadableCode, $"The results could not be read: {e.Message}"));
            }
        }
        else if (completed.Files.Raw.Count > 0)
        {
            dataset = OpenPartial(backend, completed.Files);
        }

        return new RunResult(completed.Outcome, netlist, folder, completed.Files, dataset, diagnostics);

        RunResult NotReady(IReadOnlyList<Diagnostic> problems, bool isCancelled)
        {
            diagnostics.AddRange(problems);
            return new RunResult(new RunOutcome(isCancelled ? RunStatus.Cancelled : RunStatus.Failed, null, TimeSpan.Zero, problems[0].Message), netlist, null, null, null, diagnostics);
        }

        async Task<PreparedCode> PrepareCodeAsync(IReadOnlyCollection<CodeBlockUse> uses)
        {
            try
            {
                return code is null
                    ? new PreparedCode([], [Diagnostic.Error(CodeBlocks.UnusableCode, "Code blocks cannot be used here.")])
                    : await code.PrepareAsync(uses, projectFolder, options, onEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new PreparedCode([], [Diagnostic.Info(CodeBlocks.NotBuiltCode, "The run was cancelled.")], IsCancelled: true);
            }
        }

        async Task<PreparedModels> PrepareAsync(IReadOnlyList<VerilogAUse> uses)
        {
            try
            {
                return models is null
                    ? new PreparedModels([], [Diagnostic.Error(VerilogAModels.UnusableCode, "Verilog-A models cannot be used here.")])
                    : await models.PrepareAsync(uses, options, onEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new PreparedModels([], [Diagnostic.Info(VerilogAModels.NotCompiledCode, "The run was cancelled.")], IsCancelled: true);
            }
        }
    }

    /// <summary>What a run that did not finish had got to; null when that is nothing to plot.</summary>
    private static Dataset? OpenPartial(ISimulatorBackend backend, ResultFiles files)
    {
        try
        {
            var dataset = backend.OpenResults(files);
            if (dataset.Plots.Any(p => p.Scale is not null && p.PointCount > 1))
            {
                return dataset;
            }

            dataset.Dispose();
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            // The run already says why it failed.
        }

        return null;
    }

    /// <summary>What a profile's run covers; null for an analysis without an x axis.</summary>
    public static RunExtent? ExtentOf(SimulationProfile profile, ToleranceRuns? tolerance)
    {
        ArgumentNullException.ThrowIfNull(profile);
        (double Start, double Stop)? range = profile.Analysis switch
        {
            Tran t => (t.Start?.Value ?? 0, t.Stop.Value),
            Ac a => (a.Start.Value, a.Stop.Value),
            Noise n => (n.Start.Value, n.Stop.Value),
            SParameters s => (s.Start.Value, s.Stop.Value),
            DcSweep d => (d.Start, d.Stop),
            _ => null,
        };
        return range is var (start, stop)
            ? new RunExtent(start, stop, tolerance?.Count ?? profile.Sweeps.Aggregate(1L, (runs, sweep) => runs * (sweep.RunCount ?? 1)))
            : null;
    }

    /// <summary>
    /// A simulator diagnostic that names a netlist line but no object gets the object that
    /// produced that line, so the editor can highlight it.
    /// </summary>
    public static Diagnostic MapToSchematic(Diagnostic diagnostic, SourceMap sourceMap)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        ArgumentNullException.ThrowIfNull(sourceMap);
        return diagnostic.Objects.Count == 0 && diagnostic.Location is { } location && sourceMap.OriginOfLine(location.Line) is { } origin
            ? diagnostic.For(origin.Object)
            : diagnostic;
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
