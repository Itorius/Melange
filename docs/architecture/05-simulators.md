# 05 Simulator adapters

## Abstraction

```csharp
public interface ISimulatorBackend
{
    SimulatorId Id { get; }                       // "ngspice", "ltspice", "qspice"
    string DisplayName { get; }
    INetlistDialect Dialect { get; }
    IRawReader ResultReader { get; }

    // Finds installations (registry, known paths, PATH, user setting).
    Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken ct);

    SimulatorCapabilities GetCapabilities(SimulatorInstallation installation);

    ISimulationRun CreateRun(SimulationRequest request);
}

public interface ISimulationRun : IAsyncDisposable
{
    RunId Id { get; }
    // Progress, log lines, live data chunks, diagnostics; completes when the run ends.
    IAsyncEnumerable<SimulationEvent> RunAsync(CancellationToken ct);
}

public sealed record SimulationRequest(
    SimulatorInstallation Installation,
    NetlistArtifact Netlist,
    RunFolder Folder,
    SimulationRunOptions Options);               // timeout, live streaming, extra args

public abstract record SimulationEvent
{
    public sealed record Started(DateTimeOffset At) : SimulationEvent;
    public sealed record Progress(double? Fraction, string? Stage) : SimulationEvent;
    public sealed record LogLine(string Text, LogLevel Level) : SimulationEvent;
    public sealed record LiveData(LiveDataChunk Chunk) : SimulationEvent;      // ngspice only
    public sealed record DiagnosticRaised(Diagnostic Diagnostic) : SimulationEvent;
    public sealed record Completed(RunOutcome Outcome, ResultFiles Files) : SimulationEvent;
}
```

`SimulatorCapabilities` describes analyses, native `.step`, `.meas`, noise, live
streaming, parallel runs and platform. The UI greys out options that the selected
backend cannot do, and the dialect validator reports anything that slipped through.

`SimulationService` (in `Melange.Simulation`) sits above the backends: it
netlists the snapshot, creates the run folder, starts the backend, forwards events
to the UI, maps simulator errors back through the source map, and opens the results.
It also orchestrates multi-run sweeps for engines without native `.step`, and
queues or parallelises runs according to capabilities.

## Transports

Two reusable transports implement the mechanics; backends compose them.

### Process transport

For LTspice, QSPICE and ngspice in CLI mode.

- Writes the netlist into the run folder and launches the executable with
  backend-specific arguments, working directory = run folder.
- Captures stdout/stderr, tails the simulator's log file, parses progress where
  the simulator prints it.
- Cancellation kills the whole process tree. On Windows the process is put in a
  **Job Object** with kill-on-close so no orphaned simulators survive a crash of
  Melange.
- Timeout and exit-code handling are common code; interpreting the log is the
  backend's job.

### ngspice shared library, hosted out of process

ngspice can be built as a shared library (`ngspice.dll` / `libngspice.so` /
`.dylib`) with a C API: `ngSpice_Init` registers callbacks (`SendChar`, `SendStat`,
`ControlledExit`, `SendData`, `SendInitData`, `BGThreadRunning`),
`ngSpice_Circ` loads a netlist from memory, `ngSpice_Command("bg_run")` runs it in
a background thread, and vectors can be queried afterwards.

Benefits: live data while the simulation runs (`SendData`), no temp-file round trip,
interactive `alter`/re-run. Problems: the library has global state (one circuit
engine per process), and a fatal error can take the hosting process down.

Therefore the shared library is **not** loaded into the UI process. It is hosted in
`Melange.SimHost`, a small worker executable:

```mermaid
flowchart LR
    App[Melange.App] -- named pipe / stdio, framed messages --> Host1[Melange.SimHost #1<br/>libngspice]
    App -- ... --> Host2[Melange.SimHost #2<br/>libngspice]
```

- One host process per concurrent run, which gives isolation and parallelism.
- Protocol: length-prefixed MessagePack or JSON messages (load, run, halt, resume,
  data chunk, log, done). Live data is sent in batched chunks (for example every
  50 ms) to keep the pipe cheap.
- Cancel = `bg_halt`, and if it does not respond, kill the host.
- P/Invoke via `LibraryImport` (source-generated), function pointers for callbacks.
- After the run the host can either stream all vectors back or (simpler, proposed
  for v1) write a raw file with `write` so the normal reader path is used.

CLI mode (`ngspice -b -r out.raw netlist.cir`) is kept as a fallback for users
who have an ngspice install without the shared library.

## Backends

### ngspice

- Transport: SimHost (shared lib), fallback CLI.
- Detection: bundled copy (if licensing allows, see [09](09-open-questions.md)),
  user-configured path, PATH, common install folders.
- Results: Spice3 raw (binary).
- Sweeps: orchestrated by Melange (N runs, merged into one stepped dataset) or a
  generated `.control` loop.

### LTspice

- Transport: process. Batch mode `LTspice.exe -b <netlist>` writes `<netlist>.raw`
  and `<netlist>.log` next to the netlist. (Exact flags differ between LTspice XVII
  and LTspice 24; to be confirmed against the installed version and pinned in
  integration tests.)
- Detection: current install location (`%LOCALAPPDATA%\Programs\ADI\LTspice\`),
  older `Program Files\LTC\LTspiceXVII\XVIIx64.exe`, macOS app bundle, user override.
  Wine on Linux is an open question.
- Results: LTspice raw (see [06](06-results.md)); `.meas` results and `.step`
  parameter values come from the `.log` (UTF-16 in recent versions; detect the
  encoding).
- Emits `.options plotwinsize=0` by default when the user wants exact data
  (otherwise LTspice compresses waveforms lossily). This is configurable per profile.

### QSPICE

- Transport: process. `QSPICE64.exe <netlist>.cir` produces `<netlist>.qraw`;
  `-binary`/`-ascii` select the output format. (Command-line reference to be
  confirmed against the current QSPICE manual.)
- Windows only. Capability reports "unavailable" elsewhere.
- Results: `.qraw` reader (Spice3-like with extra header fields).

### Adding a simulator later

Implement `ISimulatorBackend` + `INetlistDialect` + `IRawReader` (or reuse the
Spice3 reader), register in DI. Candidates: Xyce, PSpice (process), SIMetrix.

## Run folders

Every run gets a folder under the project's per-user state directory:

```
<project>/.melange/runs/2026-12-17T10-21-33_tran-startup_ltspice/
    netlist.net
    netlist.log
    netlist.raw
    run.json        simulator id + version, profile, snapshot hash, timings, outcome
```

- Runs are reproducible and inspectable (the user can open the netlist).
- The snapshot hash allows "results are stale" indicators and simple caching.
- Retention policy: keep the last N runs per profile (configurable).

## Decisions

- *Proposed:* `ISimulatorBackend` + `ISimulationRun` with an event stream; capabilities drive UI and validation.
- *Proposed:* ngspice shared library hosted in a separate worker process, never in the UI process.
- *Proposed:* every run writes a self-contained run folder.
