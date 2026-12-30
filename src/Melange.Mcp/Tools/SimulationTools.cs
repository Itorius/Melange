using System.ComponentModel;
using Melange.Application;
using Melange.Results.LTspice;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

internal sealed class SimulationTools(ToolContext context)
{
    private const int MaxListedRuns = 20;
    private const int MaxLogLines = 1000;

    [McpServerTool(Name = "list_simulators", Title = "List simulators", ReadOnly = true, OpenWorld = false)]
    [Description("The simulators Melange can drive and whether each is installed. Installing one is up to the user, in Melange's settings.")]
    public async Task<string> ListSimulators(CancellationToken cancellationToken)
    {
        var list = new List<object>();
        foreach (var backend in context.Host.Simulators.All)
        {
            var found = await context.Host.LocateAsync(backend, cancellationToken).ConfigureAwait(false);
            list.Add(new { backend.Id, Name = backend.DisplayName, Installed = found is not null, found?.Version });
        }

        return AgentJson.Write(new { Simulators = list });
    }

    [McpServerTool(Name = "set_simulator", Title = "Set simulator", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Picks the simulator the project runs on, by its id from list_simulators. The schematic stays as it is.")]
    public Task<string> SetSimulator([Description("The simulator's id, such as ltspice or ngspice.")] string simulator)
    {
        var backend = context.Backend(simulator);
        return context.Host.InvokeAsync(() =>
        {
            if (context.Session.Project.IsReadOnly)
            {
                throw new ToolException("The project was made by a newer version of Melange and cannot be changed.");
            }

            context.Session.SetSimulator(backend.Id);
            return AgentJson.Write(new { Simulator = backend.Id });
        });
    }

    [McpServerTool(Name = "run_simulation", Title = "Run simulation", Destructive = false, OpenWorld = false)]
    [Description("Runs a profile and waits for it. The answer says how it went, with errors tied to parts, and what the result has to read. If it takes longer than waitSeconds it goes on: follow it with get_run_status. One simulation runs at a time.")]
    public async Task<string> RunSimulation(
        IProgress<ProgressNotificationValue> progress,
        [Description("The profile's name; not needed when the project has one.")] string? profile = null,
        [Description("How long to wait for the result, in seconds.")] double waitSeconds = 45,
        [Description("Stop the simulator after this many seconds; no limit when left out.")] double? timeoutSeconds = null,
        CancellationToken cancellationToken = default)
    {
        _ = context.Folder;
        var picked = context.Profile(profile);
        var backend = context.Backend();
        var installation = await context.Host.LocateAsync(backend, cancellationToken).ConfigureAwait(false)
            ?? throw new ToolException($"{backend.DisplayName} is not installed on this computer. Only the user can install it, in Melange's settings.");
        var run = context.Runs.Start(context.Session, picked.Name, backend, installation, timeoutSeconds is { } limit ? Seconds(limit, "timeoutSeconds") : null);

        context.Host.Runs.StateChanged += Report;
        try
        {
            await run.Result.WaitAsync(Seconds(waitSeconds, "waitSeconds"), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Still running; the answer says so.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.Host.Runs.Cancel();
            throw;
        }
        finally
        {
            context.Host.Runs.StateChanged -= Report;
        }

        return await DescribeAsync(run).ConfigureAwait(false);

        void Report(object? sender, EventArgs e)
        {
            if (context.Host.Runs.Current is { Fraction: { } fraction } current)
            {
                progress.Report(new ProgressNotificationValue { Progress = (float)fraction, Total = 1, Message = current.Stage });
            }
        }
    }

    [McpServerTool(Name = "get_run_status", Title = "Get run status", ReadOnly = true, OpenWorld = false)]
    [Description("How the simulation that is running is getting on, or how the last one went, and the earlier runs of the project.")]
    public async Task<string> GetRunStatus(
        [Description("Wait up to this many seconds for a running simulation to end.")] double waitSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        var last = context.Runs.Last;
        if (last is not null && waitSeconds > 0)
        {
            try
            {
                await last.Result.WaitAsync(Seconds(waitSeconds, "waitSeconds"), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The answer says that it is still running.
            }
        }

        if (last is not null)
        {
            return await DescribeAsync(last, withHistory: true).ConfigureAwait(false);
        }

        return AgentJson.Write(new { Running = Running(), Runs = History() });
    }

    [McpServerTool(Name = "cancel_run", Title = "Stop simulation", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Stops the simulation that is running.")]
    public string CancelRun() => AgentJson.Write(new { Stopping = context.Host.Runs.Cancel() });

    [McpServerTool(Name = "get_run_log", Title = "Get run log", ReadOnly = true, OpenWorld = false)]
    [Description("The simulator's log of a run: its last lines.")]
    public string GetRunLog(
        [Description("The run, as get_run_status names it; the newest when left out.")] string? run = null,
        [Description("How many lines from the end, up to 1000.")] int lines = 100) => ReadLog(run, lines);

    internal string ReadLog(string? name, int lines)
    {
        var run = context.Runs.Find(context.Folder, name);

        // run.json says where the log is, and could say anything; only the run's own files are read.
        var folder = Path.GetFullPath(run.Folder) + Path.DirectorySeparatorChar;
        if (run.Log is not { } log || !Path.GetFullPath(log).StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(log))
        {
            throw new ToolException($"The run {RunTracker.NameOf(run)} has no log{(run.Message is { } why ? $". It ended with: {why}" : ".")}");
        }

        var all = LTspiceLogReader.Decode(File.ReadAllBytes(log)).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var shown = Math.Clamp(lines, 1, MaxLogLines);
        return (all.Length > shown ? $"[the last {shown} of {all.Length} lines]\n" : "") + string.Join('\n', all.TakeLast(shown));
    }

    private object? Running() => context.Host.Runs.Current is { } current ? new { current.Profile, current.Simulator, current.Started, current.Fraction, current.Stage } : null;

    private IEnumerable<object> History() => RunHistory.List(context.Folder).Take(MaxListedRuns).Select(r => new
    {
        Run = RunTracker.NameOf(r.Info),
        r.Profile,
        r.Info.Status,
        r.Info.Started,
        Seconds = r.Info.Duration.TotalSeconds,
    });

    private async Task<string> DescribeAsync(AgentRun run, bool withHistory = false)
    {
        var history = withHistory ? History() : null;
        if (!run.Result.IsCompleted)
        {
            return AgentJson.Write(new { Status = "running", run.Profile, Progress = Running(), Message = "Still running. Call get_run_status with waitSeconds to wait for it, or cancel_run to stop it.", Runs = history });
        }

        var result = await run.Result.ConfigureAwait(false);
        var info = result.Folder?.ReadRunInfo();
        var ordered = RunTracker.Ordered(result.Diagnostics).ToList();
        return AgentJson.Write(new
        {
            result.Outcome.Status,
            run.Profile,
            Run = info is null ? null : RunTracker.NameOf(info),
            result.Outcome.Message,
            Seconds = result.Outcome.Duration.TotalSeconds,
            Problems = SchematicTools.Any(ProblemView.Of(ordered.Take(50), run.Schematic)),
            MoreProblems = ordered.Count > 50 ? ordered.Count - 50 : (int?)null,
            Results = result.Dataset is not null && info is { Raw.Count: > 0 } ? ResultTools.Summary(context.Runs, info) : null,
            Runs = history,
        });
    }

    private static TimeSpan Seconds(double seconds, string name) => double.IsFinite(seconds) && seconds >= 0 && seconds <= 86400
        ? TimeSpan.FromSeconds(seconds)
        : throw new ToolException($"{name} must be a number of seconds, up to a day.");
}
