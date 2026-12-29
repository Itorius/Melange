# 01 UI framework and runtime

Melange uses **Avalonia 12 on .NET 10 LTS**.

## Why Avalonia

- Two surfaces are performance-critical: the **schematic canvas** (thousands of primitives, pan and zoom, hit testing,
  rubber-banding) and the **waveform plot** (millions of samples, smooth zoom). Neither is a standard control in any
  framework, so both are custom-drawn.
- The rest is ordinary app chrome: docking panes, a property grid, tree views, dialogs, menus.
- It has to run on Windows, macOS and Linux. That rules out WPF and WinUI 3, and .NET MAUI has no Linux support.
- Avalonia draws with Skia, and custom draw operations get the `SKCanvas` itself. That suits high-volume drawing better than
  WPF's retained visual tree. What one knows of WPF carries over almost directly.

.NET 10 is supported until November 2028. .NET 11 is a short-term release, so the next move is to .NET 12.

## UI architecture

- **MVVM** with CommunityToolkit.Mvvm (source-generated observable properties and commands) and compiled bindings.
- **Dependency injection** with `Microsoft.Extensions.DependencyInjection`. `App.ConfigureServices` registers the simulator
  backends and the services.
- **Docking layout** built on Dock.Avalonia ([11](11-design-system.md#workbench)).
- **Custom controls** in `Melange.Controls`:
  - `SchematicCanvas` draws the whole visible sheet in one custom draw operation, with no Avalonia control per wire or symbol.
    `SpatialIndex` (grid buckets, in `Melange.Schematic`) does culling and hit testing. Interaction is a set of *tools*
    (select, wire, place, label, probe and so on) in `Melange.Controls.Schematic.Tools`.
  - `WaveformPlot` draws decimated traces, axes and cursors ([06](06-results.md)). It is our own rather than a plotting library's,
    because decimation, cursors, cross-probing and live results are the core of the results view.
- **Theme**: Fluent as the base, with Melange's design tokens on top, light and dark ([11](11-design-system.md)).
