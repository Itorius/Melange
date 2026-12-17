# 00 Overview

## Goal

One modern, consistent desktop application covering the whole SPICE loop:

1. **Create a schematic** (components, wires, labels, hierarchy).
2. **Configure analyses** (OP, DC sweep, AC, transient, noise, parameter sweeps, measurements).
3. **Run a simulation** on an external simulator chosen per project or per run.
4. **View results** (waveforms, Bode plots, cursors, measurements, cross-probing back to the schematic).

The value proposition is the *frontend*: a better editor and viewer than the
simulators ship with, and the ability to run the same circuit on several engines.

## Owner decisions (2026-12-17)

- **Cross-platform**: Windows, macOS and Linux.
- **LTspice first**, then ngspice and QSPICE.
- **Open source under MIT**, and **no simulator is bundled**. Simulators are downloaded and
  installed from Melange's Settings ([05](05-simulators.md#provisioning-downloading-simulators-from-settings)).
- **MCP support in the future**: AI agents can drive Melange through an MCP
  server, so the UI, CLI and MCP share one application layer ([10](10-automation-mcp.md)).
- **Component library**: use the LTspice library from the user's install; prefer
  open libraries where they exist ([03](03-schematic-model.md#component-library-sources)).

## Non-goals (for now)

- Writing a SPICE engine. Melange always delegates to an external simulator.
- Redistributing simulators or vendor libraries.
- PCB layout, footprints, BOM, manufacturing outputs.
- Full lossless round-trip of LTspice `.asc` / QSPICE `.qsch` files (import is in scope, see [07](07-file-formats.md)).
- Mixed-signal / digital HDL co-simulation (Verilog in QSPICE, XSPICE code models) beyond passing them through.
- Collaboration/cloud features.

## Guiding principles

- **Headless core.** Everything except views lives in UI-free libraries. The full
  pipeline (load project, netlist, simulate, parse results) runs from a CLI and in
  tests without a window.
- **Simulator-neutral model, simulator-specific edges.** The schematic and analysis
  model know nothing about LTspice or ngspice. Dialects appear only in netlist
  writers, simulator adapters and raw-file readers.
- **Traceability.** Every netlist line and every result vector can be mapped back
  to the schematic object that produced it (source map). This powers error
  reporting and cross-probing.
- **Immutable snapshots.** The document is an immutable value; edits produce a new
  snapshot. Undo, background netlisting, autosave and diffing all fall out of this.
- **Text files that diff well.** Projects are JSON with stable ordering so they live
  happily in git.
- **Big data is normal.** Transient runs with millions of points must plot smoothly;
  the results layer is designed around decimation and memory mapping from day one.

## Big picture

```mermaid
flowchart LR
    subgraph UI["Melange.App (Avalonia)"]
        SE[Schematic editor]
        AC[Analysis config]
        WV[Waveform viewer]
    end

    subgraph Core["Headless core"]
        DOC[Schematic model<br/>immutable snapshots]
        LIB[Component and model library]
        NL[Netlister<br/>IR + dialect writers]
        SIM[Simulation orchestration]
        RES[Results<br/>readers, store, expressions]
    end

    subgraph Adapters["Simulator adapters"]
        NG[ngspice<br/>shared lib / process]
        LT[LTspice<br/>process]
        QS[QSPICE<br/>process]
    end

    SE --> DOC
    AC --> DOC
    DOC --> NL
    LIB --> NL
    NL --> SIM
    SIM --> NG & LT & QS
    NG & LT & QS -->|raw files / live data| RES
    RES --> WV
    WV -.cross-probe.-> SE
```

A run, end to end:

```mermaid
sequenceDiagram
    participant U as User
    participant App
    participant N as Netlister
    participant S as SimulationService
    participant B as Backend (e.g. LTspice)
    participant R as Results

    U->>App: Run (profile "Transient 1ms", backend LTspice)
    App->>N: Netlist(snapshot, profile, dialect)
    N-->>App: NetlistArtifact (text + source map + diagnostics)
    App->>S: Start(run request)
    S->>B: write run folder, launch
    B-->>S: progress, log lines
    B-->>S: exit code, .raw/.log paths
    S->>R: open raw file
    R-->>App: Dataset (lazy vectors)
    App->>U: plots, measurements, errors mapped to schematic
```

## Technology summary

| Concern | Choice |
|---|---|
| Language / runtime | C# on .NET 10 (LTS) |
| UI | Avalonia 12 (cross-platform, decided), MVVM with CommunityToolkit.Mvvm |
| Heavy canvases | Custom Avalonia controls drawing directly via Skia (schematic, plots) |
| Serialization | System.Text.Json with source generators |
| LTspice (first backend) | External process in batch mode; native on Windows/macOS, Wine on Linux |
| ngspice integration | Shared library (P/Invoke) hosted in a worker process, CLI as fallback |
| Simulator installs | Not bundled; downloaded from official sources via Settings |
| QSPICE | External process in batch mode (Windows only) |
| Tests | xUnit, golden files, Avalonia.Headless for view tests |

Details and alternatives are in the following documents.
