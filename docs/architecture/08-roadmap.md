# 08 Roadmap and testing

## Milestones

Owner decisions shape the order: **LTspice first**, cross-platform, no bundled
simulators. The headless pipeline and the viewer still come before the editor.
Both are useful on their own and de-risk the formats before any editor UI exists.

| # | Milestone | Content | Done when |
|---|---|---|---|
| M0 | Skeleton | Solution layout, CI on Win/Linux/macOS, `Melange.Core` (units parser, geometry), architecture test | CI green; units parser covered by tests |
| M1 | Headless LTspice pipeline | `Melange.Application` layer (used by the CLI from the start), schematic model + JSON IO, connectivity, netlist IR + LTspice writer, LTspice process backend + detection (Windows, macOS), LTspice raw + log reader, `melange-cli run project.mproj` | A hand-written RC project simulates in LTspice from the CLI and prints vectors |
| M2 | Waveform viewer | Avalonia shell, `WaveformPlot` with decimation, cursors, stepped results, opening any LTspice raw file | 10M-point transient pans/zooms smoothly |
| UI | UI foundation | Melange design system (tokens, light/dark following the OS, control styles, Lucide icons, plot theming) and the workbench shell (Dock.Avalonia docking, drawn title bar, command registry with rebindable shortcuts, command palette, status bar, notifications, start page, settings) ([11](11-design-system.md)) | Every view uses tokens only; the M2 viewer runs in the new shell with all its tests passing |
| M3 | Schematic editor + libraries | `SchematicCanvas`, place/wire/move/delete, undo, property inspector; `melange-basic` library; `ltspice` library source reading `.asy` and `cmp` from the user's install | An RC filter can be drawn from LTspice symbols, saved, reopened; works with `melange-basic` when LTspice is absent |
| M4 | Analyses and runs from the UI | Profile editor (OP, DC, AC, TRAN, `.step`, `.meas`), run with progress/log, errors mapped to parts, cross-probing | Draw, run, probe in one window |
| M5 | Simulator provisioning | Settings > Simulators, catalog, download + verification, vendor installer launch, Wine prefix for LTspice on Linux | LTspice can be installed from Settings on Windows, macOS and Linux (Wine) |
| M6 | ngspice | ngspice dialect (incl. LTspice compatibility mode), CLI backend, Spice3 raw reader, orchestrated sweeps, provisioning entries | The same circuit runs on LTspice and ngspice |
| M7 | Depth | Hierarchy, expressions, AC Bode view, LTspice `.asc` import | A hierarchical LTspice schematic opens as a project, runs, and its loop gain can be read from a Bode plot |
| M8 | Live plotting | Results of a running LTspice simulation on the plot; later ngspice SimHost with shared library, parallel runs | A long LTspice transient draws while it runs, and a stopped run keeps its results |
| M9 | MCP server | `Melange.Mcp`: headless (stdio) and attached (localhost HTTP) modes, tools for schematic, profiles, runs and results, headless sheet/plot rendering ([10](10-automation-mcp.md)) | An agent builds an RC filter, runs it on LTspice and reports the -3 dB point; the user sees the edits live and can undo them |
| M10 | Spectrum, noise, comparing runs, tolerance | Spectrum and THD of a transient run, noise analysis, an earlier run drawn over the current one, Monte Carlo and worst case with the spread on the plot | An amplifier's distortion, its noise by part and its spread over part tolerances can be read in Melange |
| UI 2 | UI overhaul | One window layout without duplicates, a project tree with sheets, simulations and runs, one results view, a parts strip, simulation setup in tabs, picking and suggesting signals, an axis per unit, named expressions, a waveform editor ([11](11-design-system.md#workbench)) | An RC filter is drawn from the strip, run, probed on two axes and found again after reopening (`WalkThroughTests`) |
| Optimizer | Parameter optimizer | Goals per profile (a cutoff, gain, margin or measurement), the parts and parameters that may change, standard values, results applied as one undo step ([13](13-optimizer.md)) | An RC filter gets a cutoff of 10 kHz with parts that can be bought |

The headless half of M9 is built; the server in the running app follows.
M10 is built before M6, M8 and M9 (owner decision, December 2026). The LTspice part of M8 follows it;
the ngspice part waits for M6.
The owner asked for installing LTspice in December 2026; so far that is built for Windows, see
[05](05-simulators.md#provisioning-downloading-simulators-from-settings).
The rest of M5 is postponed and M7 is built before M6 (owner decision, December 2026): neither other simulators nor the MCP
server were needed then. The QSPICE backend was part of M7 and waits for the other simulators.

The UI overhaul (UI 2) comes before any more features (owner decision, December 2026).

Per the working agreement, each milestone gets a short spec and is then split into
GitHub issues.

## Test strategy

| Layer | Approach |
|---|---|
| Units / geometry / expressions | Plain xUnit unit tests, property-based tests where useful (e.g. units round-trip) |
| Connectivity, ERC | Small programmatic schematics, assert nets |
| Netlisting | **Golden files**: `tests/Melange.Netlist.Tests/golden/<case>/<dialect>.cir`; a test fails on any diff, with an opt-in env var to update the goldens |
| Raw / log readers | **Fixture files** generated by real simulators (tiny circuits, several LTspice versions first) committed to the repo with expected values |
| LTspice formats | `.asy`/`.asc`/`cmp` parser tests on small hand-written fixtures. No vendor library files are committed |
| Serialization | Round-trip tests, byte-identical re-save, migration tests from every old version |
| Provisioning | Catalog schema validation, URL allowlist, verification logic with fake downloads; no real downloads in CI |
| Simulator integration | Run real simulators; `[Trait("Requires", "ltspice")]` etc., skipped when not installed. Local only at first |
| UI | View-model tests; Avalonia.Headless for canvas hit-testing and tool state machines |
| Architecture | Dependency rules from [02](02-solution-layout.md), including "UI/CLI/MCP only reference `Melange.Application`" |
| MCP (M9) | Tool contract tests through the SDK's in-memory client; snapshot tests of tool schemas |
| Performance | BenchmarkDotNet for raw parsing and decimation (run manually, not in CI) |
