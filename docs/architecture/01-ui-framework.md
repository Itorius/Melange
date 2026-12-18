# 01 UI framework and runtime

## Requirements that drive the choice

- Two performance-critical custom surfaces: the **schematic canvas** (thousands of
  primitives, pan/zoom, hit testing, rubber-banding) and the **waveform plot**
  (millions of samples, smooth zoom). Neither is a standard control in any framework;
  both will be custom-drawn whatever we pick.
- Ordinary app chrome: docking panes, property grid, tree views, dialogs, menus.
- Platform reach. ngspice runs everywhere, LTspice has a native macOS build,
  QSPICE is Windows-only. Engineers on Linux/macOS are an obvious audience for a
  frontend whose best open engine is ngspice.

## Options

| | Avalonia 12 | WPF | WinUI 3 | .NET MAUI |
|---|---|---|---|---|
| Platforms | Windows, macOS, Linux | Windows | Windows | Win, mac (Catalyst), mobile |
| Custom drawing | Skia-backed `DrawingContext`, custom draw ops with direct `SKCanvas` access | `DrawingVisual`, retained, CPU-bound for large scenes | Win2D, workable but awkward interop | Weak for this use case |
| XAML / MVVM maturity | Good, WPF-like, compiled bindings | Excellent, very mature | Moderate, smaller ecosystem | Moderate |
| Desktop control ecosystem (docking, grids) | Growing (Dock, DataGrid, TreeDataGrid, third party) | Largest | Small | Small |
| Long-term risk | Healthy OSS project with commercial backing | Maintenance mode but stable | Uncertain direction | Not desktop-first |

## Decision (decided: cross-platform)

**Avalonia 12 on .NET 10 LTS.**

- Meets the cross-platform requirement (Windows, macOS, Linux) with one codebase.
- The two hard surfaces are custom-drawn anyway; Avalonia's Skia pipeline (custom
  draw operations with direct `SKCanvas` access) is a better fit for
  high-volume drawing than WPF's retained visual tree.
- WPF knowledge transfers almost directly.

The owner confirmed cross-platform as a requirement, which rules out WPF and WinUI.
Note that LTspice (the first backend) runs natively on Windows and macOS but only
through Wine on Linux; see [05](05-simulators.md).

.NET 10 is LTS (supported until November 2028); .NET 11 is a short-term release, so
we target 10 and move to 12 (next LTS) when it ships.

## UI architecture

- **MVVM** with CommunityToolkit.Mvvm (source-generated observable properties and
  commands). Compiled bindings everywhere.
- **Dependency injection** via `Microsoft.Extensions.DependencyInjection`; simulator
  backends, readers and dialects register as services.
- **Docking layout**: schematic tabs in the centre, library browser and property
  inspector on the sides, simulation log and plots as dockable panes, built on
  `Dock.Avalonia` ([11](11-design-system.md#workbench)).
- **Custom controls** in `Melange.Controls`:
  - `SchematicCanvas` draws the whole visible sheet in one custom draw operation
    (no Avalonia control per wire or symbol). Uses a spatial index (R-tree / grid
    buckets) from the model layer for culling and hit testing. Interaction is
    implemented as *tools* (select, wire, place, move) behind a small state machine.
  - `WaveformPlot` draws decimated traces (see [06](06-results.md)), axes, cursors.
- **Theming**: Fluent theme, light/dark, user-configurable schematic colours.

## Plotting library question

ScottPlot 5 supports Avalonia and would give a working viewer quickly. A custom plot
control gives full control over decimation, cursors, cross-probing and live
streaming, which are the core of the results experience.

Proposed: start the viewer with a custom control built on the shared decimation
engine; keep ScottPlot as a fallback if schedule pressure demands it. Listed in
[09](09-open-questions.md).

## Decisions

- *Decided (owner, 2026-12-17):* cross-platform, therefore Avalonia 12. WPF/WinUI are out.
- *Proposed:* .NET 10 LTS, CommunityToolkit.Mvvm, MS DI.
- *Proposed:* schematic and waveform surfaces are custom-drawn controls, not
  composed from standard controls.
