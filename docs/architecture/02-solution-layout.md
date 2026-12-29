# 02 Solution layout

## Projects

```
Melange.sln
├─ src/
│  ├─ Melange.Core                 Units and engineering notation, geometry (integer grid),
│  │                               ids, diagnostics, small shared utilities
│  ├─ Melange.Schematic            Document model (immutable), connectivity/net extraction,
│  │                               edit operations, hierarchy, ERC
│  ├─ Melange.Library              Symbols, component definitions, SPICE model/subckt index
│  ├─ Melange.Analysis             Analysis and simulation-profile model (tran, ac, dc, op,
│  │                               noise, sweeps, measurements, saves)
│  ├─ Melange.Netlist              Netlist IR, elaboration, source map, dialect writers
│  ├─ Melange.Simulation           Backend abstraction, run orchestration, run folders,
│  │                               installation detection, provisioning (download/install)
│  ├─ Melange.Formats.LTspice       Reads LTspice files (.asy, .asc, lib/cmp databases), writes .asy and .asc
│  ├─ Melange.Simulators.Ngspice   ngspice backend (shared lib + CLI) and dialect
│  ├─ Melange.Simulators.LTspice    LTspice backend, dialect, library source (first backend)
│  ├─ Melange.Simulators.Qspice     QSPICE backend and dialect
│  ├─ Melange.SimHost              Small worker exe hosting ngspice shared lib out of process
│  ├─ Melange.Results              Dataset model, raw readers (spice3, LTspice, qraw),
│  │                               storage, decimation, expression engine, measurements
│  ├─ Melange.IO                   Project/schematic/symbol (de)serialization and migrations
│  ├─ Melange.IO.Import            Importers: LTspice .asc, (later) QSPICE, KiCad symbols
│  ├─ Melange.Application          Use cases shared by UI, CLI and MCP: document sessions,
│  │                               edits, profiles, runs, results queries, headless rendering
│  ├─ Melange.Mcp                  MCP server for AI agents: tools, resources, stdio and localhost HTTP
│  ├─ Melange.Controls             Avalonia custom controls: SchematicCanvas, WaveformPlot
│  ├─ Melange.App                  Avalonia app: views, view models, docking, services
│  └─ Melange.Cli                  Headless CLI: netlist, run, dump results (dev + CI tool)
└─ tests/
   ├─ Melange.Core.Tests
   ├─ Melange.Schematic.Tests
   ├─ Melange.Netlist.Tests        golden-file netlists per dialect
   ├─ Melange.Results.Tests        raw-file fixtures from every simulator
   ├─ Melange.Simulation.IntegrationTests   run real simulators, skipped if absent
   └─ Melange.App.Tests            Avalonia.Headless view-model and control tests
```

The layout is deliberately fine-grained at the bottom (cheap to test, enforces
boundaries) and coarse at the top. Projects can be merged later if any feel
too thin; splitting later is much harder.

## Dependency rules

```mermaid
flowchart BT
    Core
    Schematic --> Core
    Library --> Core
    Analysis --> Core
    Netlist --> Schematic & Library & Analysis
    Results --> Core
    Simulation --> Netlist & Results
    Ngspice[Simulators.*] --> Simulation
    IO --> Schematic & Library & Analysis
    FormatsLT[Formats.LTspice] --> Core
    Import --> IO & FormatsLT
    Controls --> Schematic & Library & Results
    Application --> Simulation & IO & Import
    App --> Controls & Application
    Cli --> Application
    Mcp --> Application
    Mcp --> Controls
    Cli --> Mcp
    App --> Mcp
```

- Nothing below `Melange.Controls` references Avalonia.
- `Melange.Results` does not depend on the schematic; it can open any raw file
  (useful as a standalone viewer and for testing).
- UI, CLI and MCP server only talk to `Melange.Application`; view models hold no
  domain logic ([10](10-automation-mcp.md)). As composition roots they also reference
  the simulator backends (`Melange.Simulators.*`), only to register them.
- Simulator projects depend only on abstractions; the app discovers them through DI.
- Enforced by an architecture test (e.g. NetArchTest or a simple reflection test).

## Threading model

- UI thread: views and view models only.
- Edits produce a new immutable snapshot on the UI thread (cheap, structural sharing).
- Netlisting, ERC, saving, raw-file parsing and decimation run on the thread pool and
  receive a snapshot, so they never race with editing.
- Simulations run out of process; their events are marshalled to the UI thread via
  `IAsyncEnumerable`/channels and the dispatcher.

## Build

- `Directory.Build.props` with nullable enabled, warnings as errors, analyzers.
- Central package management (`Directory.Packages.props`).
- GitHub Actions: build and unit tests on Windows/Linux/macOS. Unit tests never need
  a simulator: netlists are checked against golden files and readers against
  committed raw-file fixtures.
- Integration tests that run LTspice are local-only at first (the LTspice installer is
  not CI-friendly). Later options: install ngspice from a package manager on a Linux
  runner, and try LTspice under Wine on Linux CI.

## Decisions

- *Proposed:* the project split above, with the dependency rules enforced by a test.
- *Proposed:* a `Melange.Cli` exists from the first milestone; it is the test bed
  for the whole headless pipeline.
