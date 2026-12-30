# 02 Solution layout

## Projects

```
Melange.slnx
├─ src/
│  ├─ Melange.Core                 Engineering notation, geometry (integer grid), ids, diagnostics
│  ├─ Melange.Schematic            Document model (immutable), nets, edits and undo, hierarchy, spatial index
│  ├─ Melange.Library              Symbols, component definitions, library sources, the melange-basic library
│  ├─ Melange.Analysis             Simulation profiles: analyses, sweeps, measurements, tolerances, optimizer goals
│  ├─ Melange.Netlist              Netlist IR, elaboration, source map, dialect interface, schematic checks
│  ├─ Melange.Simulation           Backend abstraction, process transport, run folders, download of installers
│  ├─ Melange.Formats.LTspice      Reads and writes LTspice files (.asy, .asc), reads its component databases
│  ├─ Melange.Simulators.LTspice   LTspice backend: detection, dialect, log, library source
│  ├─ Melange.Simulators.Ngspice   ngspice backend: detection, dialect, log, measurements
│  ├─ Melange.Results              Dataset model, readers for LTspice and ngspice, decimation, expressions,
│  │                               spectra, measurements, CSV
│  ├─ Melange.IO                   Project, sheet and symbol files, migrations
│  ├─ Melange.IO.Import            Import of LTspice .asc
│  ├─ Melange.Application          Use cases shared by UI, CLI and MCP: open project, runs, run history, optimizer,
│  │                               export, imported models, settings, commands
│  ├─ Melange.Controls             Avalonia controls: SchematicCanvas, WaveformPlot, theme, pictures of both
│  ├─ Melange.Mcp                  MCP server for AI agents: tools, resources, stdio and localhost HTTP
│  ├─ Melange.App                  Avalonia app: views, view models, docking, services
│  └─ Melange.Cli                  Command line: netlist, run, optimize, import, export, vectors, mcp
├─ tests/
│  ├─ Melange.<Project>.Tests      One per project above, except Formats.LTspice
│  ├─ Melange.Architecture.Tests   Dependency rules, theme rules
│  ├─ Melange.Simulation.IntegrationTests   Run a real LTspice or ngspice; CI has only ngspice
│  ├─ Shared/                      Test helpers used by several projects
│  └─ fixtures/                    Files written by real simulators
├─ benchmarks/                     BenchmarkDotNet, run by hand
└─ samples/                        Example projects, also shipped with the app
```

The layout is deliberately fine-grained at the bottom (cheap to test, enforces
boundaries) and coarse at the top.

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
    Backends[Simulators.LTspice] --> Simulation & Library & FormatsLT
    Ngspice[Simulators.Ngspice] --> Simulation & Library
    IO --> Schematic & Library & Analysis
    FormatsLT[Formats.LTspice] --> Core
    Import --> IO & FormatsLT
    Controls --> Schematic & Library & Results
    Application --> Simulation & IO & Import
    App --> Controls & Application & Backends & Ngspice
    Cli --> Application & Backends & Ngspice
    Mcp --> Application
    Mcp --> Controls
    Cli --> Mcp
    App --> Mcp
```

- Only `Melange.Controls` and `Melange.App` reference Avalonia packages. `Melange.Mcp` draws pictures through the controls.
- `Melange.Results` does not depend on the schematic; it can open any raw file
  (useful as a standalone viewer and for testing).
- UI, CLI and MCP server talk to `Melange.Application`; view models hold no
  domain logic ([10](10-automation-mcp.md)). As composition roots they also reference
  the simulator backends (`Melange.Simulators.*`), only to register them.
- Simulator backends do not depend on each other; the app gets them through DI.
- `DependencyRules` in `Melange.Architecture.Tests` checks the references between the projects. A new project needs a rule there.

## Threading model

- UI thread: views and view models only.
- Edits produce a new immutable snapshot on the UI thread (cheap, structural sharing).
- Slow work, such as scanning libraries, runs and building the pyramids for decimation, happens on the thread pool. It
  gets a snapshot, so it never races with editing.
- Simulations run out of process. Their events come as an `IAsyncEnumerable` and are marshalled to the UI thread.

## Build

- `Directory.Build.props` with nullable enabled, warnings as errors, analyzers.
- Central package management (`Directory.Packages.props`).
- GitHub Actions builds and tests on Windows. The unit tests never need a simulator: netlists are checked against golden files
  and readers against committed raw files. They pass on Linux too.
- The integration tests need an installed LTspice and are run by hand ([08](08-roadmap.md#test-strategy)).
