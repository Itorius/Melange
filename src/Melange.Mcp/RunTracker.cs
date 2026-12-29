using Melange.Application;
using Melange.Core.Diagnostics;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.Mcp;

/// <summary>A run an agent started. It goes on when the call that started it stops waiting.</summary>
/// <param name="Profile">The profile it runs.</param>
/// <param name="Schematic">What it simulates.</param>
/// <param name="Result">Completes when it ends; its dataset is closed already.</param>
internal sealed record AgentRun(string Profile, SchematicDocument Schematic, Task<RunResult> Result);

/// <summary>Starts runs and finds the results of this and earlier ones in the project's run folder.</summary>
internal sealed class RunTracker(IAgentHost host)
{
    private readonly Lock _lock = new();
    private AgentRun? _last;

    public AgentRun? Last
    {
        get
        {
            lock (_lock)
            {
                return _last;
            }
        }
    }

    public AgentRun Start(DocumentSession session, string profile, ISimulatorBackend backend, SimulatorInstallation installation, TimeSpan? timeout)
    {
        lock (_lock)
        {
            if (host.Runs.Current is { } current)
            {
                throw new ToolException($"{current.Profile} is still running. Wait for it with get_run_status, or stop it with cancel_run.");
            }

            return _last = new AgentRun(profile, session.Schematic, RunAsync());
        }

        async Task<RunResult> RunAsync()
        {
            var result = await host.Runs.RunAsync(session, profile, backend, installation, new SimulationRunOptions(timeout)).ConfigureAwait(false);

            // The result tools open the files when they need them; kept open, they could not be deleted.
            result.Dataset?.Dispose();
            return result;
        }
    }

    /// <summary>A run by the name of its folder; the newest one when none is given.</summary>
    public RunInfo Find(string projectFolder, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return RunHistory.List(projectFolder).FirstOrDefault()?.Info ?? throw new ToolException("The project has no finished runs. Call run_simulation first.");
        }

        var folder = Path.Combine(RunHistory.RunsFolder(projectFolder), name);
        return (Path.GetFileName(name) == name && name is not ("." or "..") && Directory.Exists(folder) ? RunFolder.Open(folder).ReadRunInfo() : null)
            ?? throw new ToolException($"There is no finished run '{name}'. get_run_status lists the runs.");
    }

    public static string NameOf(RunInfo run) => Path.GetFileName(Path.TrimEndingDirectorySeparator(run.Folder));

    /// <summary>Opens the results of a run; dispose them.</summary>
    public Dataset Open(RunInfo run)
    {
        var backend = host.Simulators.Find(run.SimulatorId) ?? throw new ToolException($"The run was made with {run.SimulatorId}, which this server does not have.");
        if (run.Raw.Count == 0)
        {
            throw new ToolException($"The run {NameOf(run)} has no results{(run.Message is { } why ? $": {why}" : "")}. get_run_log says more.");
        }

        try
        {
            return backend.OpenResults(new ResultFiles(run.Netlist ?? "", run.Log, run.Raw));
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"The results of {NameOf(run)} could not be read: {e.Message}", e);
        }
    }

    /// <summary>Errors first, so that a cut list keeps what matters.</summary>
    public static IEnumerable<Diagnostic> Ordered(IEnumerable<Diagnostic> diagnostics) => diagnostics.OrderByDescending(d => d.Severity);
}
