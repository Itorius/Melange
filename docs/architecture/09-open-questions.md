# 09 Open questions

## Decided by the owner (2026-12-17)

| Question | Decision | Where it shows up |
|---|---|---|
| Target platforms | **Cross-platform** (Windows, macOS, Linux) | Avalonia confirmed ([01](01-ui-framework.md)); LTspice via Wine on Linux ([05](05-simulators.md)) |
| First simulator | **LTspice**, then ngspice, then QSPICE | Roadmap ([08](08-roadmap.md)) |
| Licence | **MIT** (see `LICENSE`). Dependencies must be MIT-compatible (permissive, or LGPL used as a separate library) | `LICENSE`, dependency choices |
| Bundling | **No simulators bundled**; they are downloadable from Settings | Provisioning ([05](05-simulators.md#provisioning-downloading-simulators-from-settings)) |
| Open libraries | **KiCad simulation symbols skipped for now**; revisit after the LTspice milestones. v1 ships only `melange-basic` and reads the LTspice library | Library sources ([03](03-schematic-model.md#component-library-sources)) |
| LTspice on Linux | **Best-effort Wine support accepted**: Melange manages a Wine prefix and launches LTspice through it | [05](05-simulators.md) |
| MCP | **Support MCP in the future**: planned as an MCP server (M9), with a shared application layer from M1 | [10](10-automation-mcp.md) |
| Component library | **LTspice library**, unless open libraries exist | Library sources ([03](03-schematic-model.md#component-library-sources)) |

## Still open (technical defaults)

None of these block the start. Each has a recommendation that the plan assumes
unless the owner says otherwise.

1. **Interop depth.** LTspice `.asc` import is planned. Should Melange also export
   `.asc` so designs can be handed to LTspice users?
   *Recommendation:* import only in v1.

2. **Netlist-only workflow.** Open an existing `.cir`/`.net` and simulate/plot it
   without a schematic?
   *Recommendation:* yes, it's cheap given the headless pipeline.

3. **Runtime version.** .NET 10 (LTS, until Nov 2028) vs .NET 11 (STS).
   *Recommendation:* .NET 10.

4. **Waveform plotting.** Custom control vs ScottPlot.
   *Recommendation:* custom control on a UI-free decimation engine.

5. **Project file shape.** Folder with one file per sheet vs a single-file project.
   *Recommendation:* folder ([07](07-file-formats.md)).

6. **LTspice waveform compression default.** Exact data (`plotwinsize=0`, bigger
   files) vs LTspice's default lossy compression.
   *Recommendation:* exact by default, toggle per profile.

7. **Parameter sweeps on ngspice** (M6). Orchestrate N runs from Melange vs generate
    `.control` scripts.
    *Recommendation:* orchestrate from Melange.

8. **MCP direction.** The plan assumes Melange is an MCP *server* (agents drive
   Melange). Should Melange also be an MCP *client*, e.g. a built-in assistant
   panel that calls a model and other MCP servers (datasheets, part search)?
   *Recommendation:* server first (M9); decide on a built-in assistant after that.

## Process

9. **GitHub repository.** The local repo has no remote yet. Once the plan is
    approved, create the GitHub repository, then split M0 and M1 into issues.
