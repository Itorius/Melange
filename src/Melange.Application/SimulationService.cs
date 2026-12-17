using System.Security.Cryptography;
using System.Text;
using Melange.Core.Diagnostics;
using Melange.Netlist;
using Melange.Results;
using Melange.Simulation;

namespace Melange.Application;

/// <summary>What a run produced.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Netlist">The netlist and the problems found making it.</param>
/// <param name="Folder">The run folder, or null when the netlist had errors and nothing ran.</param>
/// <param name="Files">The files the simulator wrote, or null when nothing ran.</param>
/// <param name="Dataset">The results, or null when the run failed or they could not be read. Dispose it.</param>
/// <param name="Diagnostics">Netlist problems and simulator errors, mapped to schematic objects where possible.</param>
public sealed record RunResult(
    RunOutcome Outcome,
    NetlistResult Netlist,
    RunFolder? Folder,
    ResultFiles? Files,
    Dataset? Dataset,
    IReadOnlyList<Diagnostic> Diagnostics);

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
public sealed class SimulationService(NetlistService netlists, TimeProvider? time = null)
{
    public const string ResultsUnreadableCode = "results.unreadable";
    public const string NoProjectFolderCode = "run.no-project-folder";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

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

        var (project, projectFolderOrNull) = session.Snapshot();
        var profile = project.FindProfile(profileName) ?? throw new ArgumentException($"The project has no profile named '{profileName}'.", nameof(profileName));
        var netlist = netlists.Netlist(project.Schematic, profile, backend.Dialect, $"{project.Name} - {profile.Name}");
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

        var folder = RunFolder.Create(projectFolder, profile.Name, backend.Id, _time.GetUtcNow());
        options ??= new SimulationRunOptions();
        options = options with { SnapshotHash = options.SnapshotHash ?? Hash(netlist.Artifact.Text) };
        var request = new SimulationRequest(installation, netlist.Artifact, folder, profile.Name, options);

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

        return new RunResult(completed.Outcome, netlist, folder, completed.Files, dataset, diagnostics);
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
