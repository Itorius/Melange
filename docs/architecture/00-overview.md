# 00 Overview

## Goal

One modern, consistent desktop application covering the whole SPICE loop:

1. **Create a schematic** (components, wires, labels, hierarchy).
2. **Configure analyses** (OP, DC sweep, AC, transient, noise, parameter sweeps, measurements).
3. **Run a simulation** on an external simulator.
4. **View results** (waveforms, Bode plots, cursors, measurements, cross-probing back to the schematic).

The value proposition is the *frontend*: a better editor and viewer than the
simulators ship with. The design lets the same circuit run on several engines. LTspice and
ngspice are supported ([05](05-simulators.md)), and QSPICE is planned ([08](08-roadmap.md)).

No simulator is bundled. Melange uses the LTspice that is installed, its component library included, and on Windows can start its
installer or unpack ngspice ([05](05-simulators.md#provisioning)).

## Non-goals (for now)

- Writing a SPICE engine. Melange always delegates to an external simulator.
- Redistributing simulators or vendor libraries.
- PCB layout, footprints, BOM, manufacturing outputs.
- Lossless round trips of LTspice `.asc` files. Import and export exist and report what they leave out ([07](07-file-formats.md)).
- Mixed-signal / digital HDL co-simulation (Verilog in QSPICE, XSPICE code models) beyond passing them through.
- Collaboration/cloud features.

## Guiding principles

- **Headless core.** Everything except views lives in UI-free libraries. The full
  pipeline (load project, netlist, simulate, parse results) runs from a CLI and in
  tests without a window.
- **Simulator-neutral model, simulator-specific edges.** The schematic and analysis
  model know nothing about LTspice. Dialects appear only in netlist
  writers, simulator adapters and raw-file readers.
- **Traceability.** Every netlist line and every result vector can be mapped back
  to the schematic object that produced it (source map). This powers error
  reporting and cross-probing.
- **Immutable snapshots.** The document is an immutable value; edits produce a new
  snapshot. Undo, background netlisting, autosave and diffing all fall out of this.
- **Text files that diff well.** Projects are JSON with stable ordering so they live
  happily in git.
- **Big data is normal.** Transient runs with millions of points must plot smoothly;
  the results layer is built around decimation and memory mapping.

## Big picture

```mermaid
flowchart LR
    subgraph UI["Melange.App (Avalonia)"]
        SE[Schematic editor]
        AC[Simulation setup]
        WV[Results view]
    end

    CLI[Melange.Cli]
    MCP[Melange.Mcp<br/>AI agents]
    APP[Melange.Application<br/>use cases, open project, undo]

    subgraph Core["Headless core"]
        DOC[Schematic model<br/>immutable snapshots]
        LIB[Component and model library]
        NL[Netlister<br/>IR + dialect writers]
        SIM[Simulation orchestration]
        RES[Results<br/>readers, store, expressions]
    end

    LT[LTspice<br/>separate process]

    UI & CLI & MCP --> APP
    APP --> DOC & LIB & SIM & RES
    DOC --> NL
    LIB --> NL
    NL --> SIM
    SIM --> LT
    LT -->|raw file, also while it is written| RES
    WV -.cross-probe.-> SE
```

A run, end to end:

```mermaid
sequenceDiagram
    participant U as User
    participant App
    participant S as SimulationService
    participant N as Netlister
    participant B as Backend (e.g. LTspice)
    participant R as Results

    U->>App: Run (profile "Transient")
    App->>S: Run the profile of the open project
    S->>N: snapshot, profile, dialect
    N-->>S: NetlistArtifact (text + source map + diagnostics)
    S->>B: write run folder, launch
    B-->>S: progress, log lines, results so far
    B-->>S: exit code, .raw/.log paths
    S->>R: open raw file
    R-->>App: Dataset (lazy vectors)
    App->>U: plots, measurements, errors mapped to schematic
```

## Technology summary

| Concern | Choice |
|---|---|
| Language / runtime | C# on .NET 10 (LTS) |
| UI | Avalonia 12, MVVM with CommunityToolkit.Mvvm |
| Heavy canvases | Custom Avalonia controls drawing directly via Skia (schematic, plots) |
| Serialization | System.Text.Json |
| LTspice, ngspice | External processes in batch mode |
| AI agents | MCP server on the official C# SDK |
| Installer and updates | Velopack, for Windows ([12](12-releases.md)) |
| Tests | xUnit, golden files, Avalonia.Headless for view tests |

## Platforms

The code is cross-platform, and all tests that need no simulator also run on Linux.

| | Windows | macOS | Linux |
|---|---|---|---|
| Editor and results view | Yes | Yes, from source | Yes, from source |
| Runs LTspice | Yes | Finds and starts it, but this has not been tested | Not yet: Wine support is planned |
| Runs ngspice | Yes | Yes, but this has not been tested | Yes |
| Installer and updates | Yes (x64) | Planned | Planned |
