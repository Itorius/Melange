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
    // Progress, log lines, results so far, diagnostics; completes when the run ends.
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
    public sealed record LiveData(string Path, Plot Plot, ...) : SimulationEvent; // everything so far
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
- With `SimulationRunOptions.LiveResults`, the LTspice backend looks at the raw file every 250 ms
  while the simulator writes it and reports the results so far, see
  [live data](06-results.md#live-data). `RunExtent` (what the run is going to cover) turns the last
  point into a progress fraction.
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

Order of implementation (owner decision): **LTspice first**, then ngspice, then QSPICE.

### LTspice (first backend)

- Platforms: native on Windows and macOS; on Linux only through **Wine**. Since
  Melange is cross-platform and LTspice comes first, Wine support is part of the
  LTspice backend from the start: a configurable launcher (`wine`, a custom
  `WINEPREFIX`, or a user-supplied command prefix), with path translation between
  Linux paths and Wine `Z:\` paths for netlist and output files.
  Linux support through Wine is **best effort** (owner decision): ADI does not support
  Wine, so known issues are documented rather than worked around at any cost.
- Transport: process. Batch mode `LTspice.exe -b <netlist>` writes `<netlist>.raw`
  and `<netlist>.log` next to the netlist. (Exact flags differ between LTspice XVII
  and LTspice 24; to be confirmed against the installed version and pinned in
  integration tests.)
- Detection: current install location (`%LOCALAPPDATA%\Programs\ADI\LTspice\`),
  older `Program Files\LTC\LTspiceXVII\XVIIx64.exe`, macOS app bundle, user override.
  `WINEPREFIX` scan on Linux.
- Also reports the LTspice library location, which the `ltspice` library source uses
  ([03](03-schematic-model.md#component-library-sources)).
- Results: LTspice raw (see [06](06-results.md)); `.meas` results and `.step`
  parameter values come from the `.log` (UTF-16 in recent versions; detect the
  encoding).
- Emits `.options plotwinsize=0` by default when the user wants exact data
  (otherwise LTspice compresses waveforms lossily). This is configurable per profile.

### ngspice

- Transport: SimHost (shared lib), fallback CLI.
- Detection: Melange-managed install (see provisioning), user-configured path,
  PATH, common install folders, Homebrew on macOS, distro packages on Linux.
  ngspice is never bundled with Melange.
- When the circuit uses LTspice models, the dialect enables ngspice's LTspice
  compatibility mode (`ngbehavior=lt`).
- Results: Spice3 raw (binary).
- Sweeps: orchestrated by Melange (N runs, merged into one stepped dataset) or a
  generated `.control` loop.

### QSPICE

- Transport: process. `QSPICE64.exe <netlist>.cir` produces `<netlist>.qraw`;
  `-binary`/`-ascii` select the output format. (Command-line reference to be
  confirmed against the current QSPICE manual.)
- Windows only. Capability reports "unavailable" elsewhere.
- Results: `.qraw` reader (Spice3-like with extra header fields).

### Adding a simulator later

Implement `ISimulatorBackend` + `INetlistDialect` + `IRawReader` (or reuse the
Spice3 reader), register in DI. Candidates: Xyce, PSpice (process), SIMetrix.

## Provisioning: downloading simulators from Settings

**Built so far (December 2026): LTspice on Windows (x64).** While LTspice is not found, Settings >
Simulators offers to install it, and so does the message when Run does not find it.
`SimulatorInstaller` downloads the installer named in `LTspiceDownloads`, only over HTTPS and only
from analog.com, checks its pinned SHA-256, and opens it with `msiexec /i`. LTspice is looked for again
when the installer closes. LTspice unpacks its library itself, so its parts are added when Melange's
window is next activated after that, without a restart (`InstalledLibraries`).

Different from the plan below, for now:

- The catalog is code, not `simulators.json`: a newer LTspice is offered after a Melange update.
- macOS gets a link to the download page. The package is replaced under one address, so it has no
  hash to pin, and it is signed with the Developer ID of a person, not of Analog Devices (seen with
  26.2.1), so the signature does not say that the package is theirs.
- Linux gets the link too, until Melange runs LTspice under Wine. So does Windows on Arm, which the
  installer refuses.

The plan:

Owner decision: Melange bundles **no** simulator. Instead, Settings > Simulators
lets the user find, download and install them.

```mermaid
flowchart LR
    M[Simulator catalog<br/>simulators.json] --> S[Settings > Simulators]
    D[Detection] --> S
    S -->|user clicks Install, confirms| DL[Download from official URL]
    DL --> V[Verify: SHA-256 or code signature]
    V --> I{Install method}
    I -->|vendor installer| VI[Launch vendor installer<br/>user accepts the vendor EULA]
    I -->|archive| X[Extract into Melange's simulators folder]
    I -->|package manager| PM[Show the command, e.g. apt / brew]
    VI & X & PM --> D
```

```csharp
public interface ISimulatorProvisioner
{
    SimulatorId Simulator { get; }
    IReadOnlyList<CatalogEntry> GetEntries(Platform platform);   // from the catalog
    Task<ProvisioningResult> InstallAsync(CatalogEntry entry,
        IProgress<ProvisioningProgress> progress, CancellationToken ct);
}
```

- **Catalog.** A versioned JSON manifest (`simulators.json`) kept in the Melange
  repository and fetched over HTTPS, with a copy built into the app for offline
  use. Per simulator and platform it lists: version, official download URL, install
  method, verification data, licence/EULA URL and download size. Updating the catalog
  needs no app release.
- **Official sources only.** URLs must be on an allowlist of vendor domains
  (analog.com for LTspice, the ngspice project's SourceForge downloads, qorvo.com for
  QSPICE). HTTPS only.
- **Verification.** A pinned SHA-256 when the vendor publishes versioned files.
  Several vendors serve an unversioned "latest" installer whose hash changes, so
  for those we check the code signature (Authenticode publisher on Windows,
  `codesign`/notarization on macOS) instead. A download that fails verification is
  deleted and never run.
- **Licences stay with the user.** Melange shows the vendor, the licence link and the
  size and asks for confirmation before downloading. Vendor installers run
  interactively, so the user accepts the vendor's EULA in the vendor's own UI.
  Melange never accepts it for them.
- **Install methods per platform (initial plan):**

| Simulator | Windows | macOS | Linux |
|---|---|---|---|
| LTspice | Vendor installer | Vendor installer (pkg/dmg) | Vendor Windows installer run under Wine in a Melange-managed `WINEPREFIX` (requires Wine to be installed) |
| ngspice | Official zip (exe + shared DLL) extracted into Melange's folder | Show `brew install ngspice` | Show distro package command (`ngspice`, `libngspice0`) |
| QSPICE | Vendor installer | n/a | Possibly Wine, later |

- **Locations.** Melange-managed installs (archives, Wine prefix) live under the
  per-user app data folder (`.../Melange/simulators/<id>/<version>/`). Installs made
  by vendor installers or package managers live where those put them. Melange only
  *detects* them and never modifies or uninstalls them.
- **Updates.** Settings shows when the catalog lists a newer version. No automatic
  updates.
- **Manual path** is always possible (offline machines, custom builds).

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
- *Decided (owner):* LTspice is the first backend; no simulator is bundled. Simulators
  are installed from Settings. *Proposed:* the catalog, verification and install
  methods above.
