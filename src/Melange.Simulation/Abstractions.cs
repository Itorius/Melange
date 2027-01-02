using Melange.Core.Diagnostics;
using Melange.Library.VerilogA;
using Melange.Netlist;
using Melange.Results;

namespace Melange.Simulation;

/// <summary>A simulator found on this machine.</summary>
/// <param name="SimulatorId">The backend id, such as <c>ltspice</c>.</param>
/// <param name="Executable">Full path of the program to run.</param>
/// <param name="Version">The version, when it could be read.</param>
/// <param name="Source">How it was found: a known location or a user setting.</param>
/// <param name="LibraryFolder">The simulator's own component library folder, when it has one.</param>
public sealed record SimulatorInstallation(string SimulatorId, string Executable, string? Version, string Source, string? LibraryFolder = null)
{
    /// <summary>Why it cannot be used although it is there, in words that end a sentence; null when nothing is known to be wrong.</summary>
    public string? Problem { get; init; }
}

/// <summary>Limits for one run.</summary>
/// <param name="Timeout">Kill the simulator after this long; null for no limit.</param>
/// <param name="SnapshotHash">Identifies the schematic snapshot, recorded in run.json.</param>
public sealed record SimulationRunOptions(TimeSpan? Timeout = null, string? SnapshotHash = null)
{
    /// <summary>Report results while the simulator works (<see cref="SimulationEvent.LiveData"/>), when it can be followed.</summary>
    public bool LiveResults { get; init; }

    /// <summary>How often <see cref="LiveResults"/> are looked for.</summary>
    public TimeSpan LiveInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>After how many bytes of the result file <see cref="LiveResults"/> stop following the run.</summary>
    public long LiveMaxBytes { get; init; } = ILiveResults.DefaultMaxBytes;

    /// <summary>What the run covers, for its progress; null when not known.</summary>
    public RunExtent? Extent { get; init; }

    /// <summary>
    /// Asks the user whether models that came with the project may be built and loaded, as they are native code; null where nobody can be
    /// asked, and then such a project does not run. Asked once for each model, as the answer yes is kept.
    /// </summary>
    public Func<IReadOnlyList<VerilogAModel>, CancellationToken, ValueTask<bool>>? AgreeToModels { get; init; }

    /// <summary>
    /// Asks the user whether the code of a project that was not made here may be built and run; given the names of the source files. Null where
    /// nobody can be asked. Asked once for each project folder.
    /// </summary>
    public Func<IReadOnlyList<string>, CancellationToken, ValueTask<bool>>? AgreeToCode { get; init; }
}

/// <summary>Everything needed to run one simulation.</summary>
public sealed record SimulationRequest(
    SimulatorInstallation Installation,
    NetlistArtifact Netlist,
    RunFolder Folder,
    string ProfileName,
    SimulationRunOptions Options)
{
    /// <summary>The full paths of the compiled models (<c>.osdi</c>) to load. The user has agreed to them.</summary>
    public IReadOnlyList<string> CompiledModels { get; init; } = [];

    /// <summary>The code blocks, each with the full path of its built library. The user has agreed to them.</summary>
    public IReadOnlyList<(CodeBlockUse Use, string Path)> CodeBlocks { get; init; } = [];
}

public enum RunStatus
{
    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
}

/// <summary>How a run ended.</summary>
public sealed record RunOutcome(RunStatus Status, int? ExitCode, TimeSpan Duration, string? Message = null)
{
    public bool Succeeded => Status == RunStatus.Succeeded;
}

/// <summary>The files a run produced.</summary>
/// <param name="Netlist">The netlist that was simulated.</param>
/// <param name="Log">The simulator's log, if written.</param>
/// <param name="Raw">Result files (main results first), if any.</param>
public sealed record ResultFiles(string Netlist, string? Log, IReadOnlyList<string> Raw);

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>Something that happened during a run, in order. The last event is always <see cref="Completed"/>.</summary>
public abstract record SimulationEvent
{
    private SimulationEvent()
    {
    }

    public sealed record Started(DateTimeOffset At, int ProcessId) : SimulationEvent;

    public sealed record Progress(double? Fraction, string? Stage) : SimulationEvent;

    public sealed record LogLine(string Text, LogLevel Level) : SimulationEvent;

    /// <summary>The results so far, a few times a second. Each one replaces the one before and stays as it is.</summary>
    /// <param name="Path">The result file being written.</param>
    /// <param name="Plot">The points so far.</param>
    /// <param name="Netlist">What is simulated, to name nets and parts.</param>
    /// <param name="XRange">Where the x axis starts and stops when the run is complete; null when not known.</param>
    public sealed record LiveData(string Path, Plot Plot, NetlistArtifact Netlist, (double From, double To)? XRange) : SimulationEvent;

    public sealed record DiagnosticRaised(Diagnostic Diagnostic) : SimulationEvent;

    public sealed record Completed(RunOutcome Outcome, ResultFiles Files) : SimulationEvent;
}

/// <summary>One simulation. Enumerate <see cref="RunAsync"/> once to run it.</summary>
public interface ISimulationRun : IAsyncDisposable
{
    RunFolder Folder { get; }

    /// <summary>Runs the simulation and reports what happens; cancelling stops the simulator.</summary>
    IAsyncEnumerable<SimulationEvent> RunAsync(CancellationToken cancellationToken = default);
}

/// <summary>A simulator Melange can drive (docs/architecture/05-simulators.md).</summary>
public interface ISimulatorBackend
{
    string Id { get; }

    string DisplayName { get; }

    INetlistDialect Dialect { get; }

    /// <summary>Finds installations on this machine, the user's configured one first.</summary>
    Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken cancellationToken = default);

    ISimulationRun CreateRun(SimulationRequest request);

    /// <summary>Opens the results of a finished run; throws <see cref="RawFormatException"/> when they cannot be read.</summary>
    Dataset OpenResults(ResultFiles files);

    /// <summary>Whether <paramref name="path"/> looks like a result file this simulator writes.</summary>
    bool CanReadResults(string path);
}
