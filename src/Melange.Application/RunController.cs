using Melange.Analysis;
using Melange.Application.Optimization;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.Application;

/// <summary>Where a run is, for the status bar: which profile, since when, and how far along.</summary>
/// <param name="Profile">The profile that is running.</param>
/// <param name="Simulator">The simulator's display name.</param>
/// <param name="Started">When the run started.</param>
/// <param name="Fraction">How far along it is from 0 to 1, when the simulator says.</param>
/// <param name="Stage">What it is doing, when the simulator says.</param>
/// <param name="IsCancelling">Cancel was asked for and the run has not stopped yet.</param>
public sealed record RunProgress(string Profile, string Simulator, DateTimeOffset Started, double? Fraction, string? Stage, bool IsCancelling)
{
    /// <summary>For the optimizer, how many sets of values it has simulated; null for an ordinary run.</summary>
    public int? Simulations { get; init; }
}

/// <summary>
/// Runs one simulation at a time for a project (M4): starts and cancels it, keeps its progress for the UI, and
/// remembers what the last run of each profile simulated so the results can be marked stale after an edit.
/// Shared by the app and the CLI. Events are raised on the thread that runs the simulation; the UI marshals them.
/// </summary>
public sealed class RunController(SimulationService simulation, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (SchematicDocument Schematic, SimulationProfile Profile)> _lastRuns = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cancel;
    private (SchematicDocument Schematic, SimulationProfile Profile)? _running;

    /// <summary>The run going on now, or null when none is.</summary>
    public RunProgress? Current { get; private set; }

    public bool IsRunning => Current is not null;

    /// <summary>Raised when a run starts, makes progress, is asked to cancel, or ends.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Every event of the run (log lines, diagnostics mapped to parts, completion), as it happens.</summary>
    public event EventHandler<SimulationEvent>? EventRaised;

    /// <summary>
    /// Runs a profile. Throws <see cref="InvalidOperationException"/> when a run is already going on; cancelling
    /// through <paramref name="cancellationToken"/> or <see cref="Cancel"/> ends it with <see cref="RunStatus.Cancelled"/>.
    /// </summary>
    public async Task<RunResult> RunAsync(
        DocumentSession session,
        string profileName,
        ISimulatorBackend backend,
        SimulatorInstallation installation,
        SimulationRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(backend);

        session.RereadCode();
        var (project, _) = session.Snapshot();
        var profile = project.FindProfile(profileName) ?? throw new ArgumentException($"The project has no profile named '{profileName}'.", nameof(profileName));

        var cancel = Begin(new RunProgress(profile.Name, backend.DisplayName, _time.GetUtcNow(), null, null, false), (project.Schematic, profile), cancellationToken);
        try
        {
            var result = await simulation.RunAsync(session, profile.Name, backend, installation, options, OnEvent, cancel.Token).ConfigureAwait(false);
            if (result.Folder is not null)
            {
                lock (_lock)
                {
                    _lastRuns[profile.Name] = (project.Schematic, profile);
                }
            }

            return result;
        }
        finally
        {
            End(cancel);
        }
    }

    /// <summary>
    /// Finds values that reach the goals of a profile (<see cref="SimulationProfile.Optimization"/>). It takes the place of a run, so
    /// it throws <see cref="InvalidOperationException"/> when one is going on, and <see cref="Cancel"/> ends it with the
    /// best values so far. The schematic is not changed: see <see cref="OptimizationResult.Edit"/>.
    /// </summary>
    public async Task<OptimizationResult> OptimizeAsync(
        DocumentSession session,
        string profileName,
        ISimulatorBackend backend,
        SimulatorInstallation installation,
        SimulationRunOptions? options = null,
        Action<OptimizationProgress>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(installation);

        session.RereadCode();
        var (project, folder) = session.Snapshot();
        var profile = project.FindProfile(profileName) ?? throw new ArgumentException($"The project has no profile named '{profileName}'.", nameof(profileName));
        var cancel = Begin(new RunProgress(profile.Name, backend.DisplayName, _time.GetUtcNow(), null, null, false) { Simulations = 0 }, null, cancellationToken);
        try
        {
            return await new Optimizer(simulation).RunAsync(project.Schematic, profile, folder, backend, installation, options, progress =>
            {
                lock (_lock)
                {
                    if (Current is not null)
                    {
                        Current = Current with { Simulations = progress.Simulations };
                    }
                }

                StateChanged?.Invoke(this, EventArgs.Empty);
                onProgress?.Invoke(progress);
            }, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            End(cancel);
        }
    }

    private CancellationTokenSource Begin(RunProgress progress, (SchematicDocument, SimulationProfile)? running, CancellationToken cancellationToken)
    {
        CancellationTokenSource cancel;
        lock (_lock)
        {
            if (Current is not null)
            {
                throw new InvalidOperationException($"{Current.Profile} is still running.");
            }

            cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _cancel = cancel;
            _running = running;
            Current = progress;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return cancel;
    }

    private void End(CancellationTokenSource cancel)
    {
        lock (_lock)
        {
            Current = null;
            _cancel = null;
            _running = null;
        }

        cancel.Dispose();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks the running simulation to stop; false when nothing is running.</summary>
    public bool Cancel()
    {
        lock (_lock)
        {
            if (_cancel is null || Current is null)
            {
                return false;
            }

            Current = Current with { IsCancelling = true };
            _cancel.Cancel();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Whether the profile has been run (and got as far as the simulator) since the controller was made.</summary>
    public bool HasRun(string profileName)
    {
        lock (_lock)
        {
            return _lastRuns.ContainsKey(profileName);
        }
    }

    /// <summary>
    /// Whether the schematic or the profile changed since the profile's last run, so its results no longer
    /// match what is on screen. False when the profile has not run.
    /// </summary>
    /// <param name="session">The document.</param>
    /// <param name="profileName">The profile.</param>
    /// <param name="running">Ask about the run going on instead of the last one, for results shown during it.</param>
    public bool IsStale(DocumentSession session, string profileName, bool running = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        (SchematicDocument Schematic, SimulationProfile Profile) last;
        lock (_lock)
        {
            if (running && _running is { } current && string.Equals(current.Profile.Name, profileName, StringComparison.OrdinalIgnoreCase))
            {
                last = current;
            }
            else if (!_lastRuns.TryGetValue(profileName, out last))
            {
                return false;
            }
        }

        // Snapshots are immutable, so an unchanged schematic is the same object.
        return !ReferenceEquals(session.Schematic, last.Schematic) && !Equals(session.Schematic, last.Schematic)
            || !Equals(session.FindProfile(profileName), last.Profile);
    }

    private ValueTask OnEvent(SimulationEvent item)
    {
        if (item is SimulationEvent.Progress progress)
        {
            lock (_lock)
            {
                if (Current is not null)
                {
                    Current = Current with { Fraction = progress.Fraction, Stage = progress.Stage };
                }
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        EventRaised?.Invoke(this, item);
        return ValueTask.CompletedTask;
    }
}
