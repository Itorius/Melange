# 09 Open questions

## Decided by the owner (2026-12-17)

| Question | Decision | Where it shows up |
|---|---|---|
| Target platforms | **Cross-platform** (Windows, macOS, Linux) | Avalonia confirmed ([01](01-ui-framework.md)); LTspice via Wine on Linux ([05](05-simulators.md)) |
| First simulator | **LTspice**, then ngspice, then QSPICE | Roadmap ([08](08-roadmap.md)) |
| Licence | **MIT** (see `LICENSE`). Dependencies must be MIT-compatible (permissive, or LGPL used as a separate library) | `LICENSE`, dependency choices |
| Bundling | **No simulators bundled**; they are downloadable from Settings | Provisioning ([05](05-simulators.md#provisioning-downloading-simulators-from-settings)) |
| Component library | **LTspice library**, unless open libraries exist | Library sources ([03](03-schematic-model.md#component-library-sources)) |

## Still open

Each has a recommendation that the plan currently assumes.

1. **Open libraries to adopt.** Candidates: KiCad's simulation symbols
   (CC-BY-SA 4.0 with a design exception, so attribution and share-alike apply to
   the library files themselves), plus vendor SPICE models that allow redistribution.
   *Recommendation:* ship only the small own `melange-basic` set in v1, evaluate
   KiCad's symbols later, and rely on LTspice's library for breadth.

2. **Linux support level for LTspice.** Wine works for many users but is not
   supported by ADI.
   *Recommendation:* best effort: Melange manages a Wine prefix and launches LTspice
   through it, and documents known issues. ngspice (M6) is the fully native option on Linux.

3. **Interop depth.** LTspice `.asc` import is planned. Should Melange also export
   `.asc` so designs can be handed to LTspice users?
   *Recommendation:* import only in v1.

4. **Netlist-only workflow.** Open an existing `.cir`/`.net` and simulate/plot it
   without a schematic?
   *Recommendation:* yes, it's cheap given the headless pipeline.

5. **Runtime version.** .NET 10 (LTS, until Nov 2028) vs .NET 11 (STS).
   *Recommendation:* .NET 10.

6. **Waveform plotting.** Custom control vs ScottPlot.
   *Recommendation:* custom control on a UI-free decimation engine.

7. **Project file shape.** Folder with one file per sheet vs a single-file project.
   *Recommendation:* folder ([07](07-file-formats.md)).

8. **LTspice waveform compression default.** Exact data (`plotwinsize=0`, bigger
   files) vs LTspice's default lossy compression.
   *Recommendation:* exact by default, toggle per profile.

9. **Parameter sweeps on ngspice** (M6). Orchestrate N runs from Melange vs generate
    `.control` scripts.
    *Recommendation:* orchestrate from Melange.

## Process

10. **GitHub repository.** The local repo has no remote yet. Once the plan is
    approved, create the GitHub repository, then split M0 and M1 into issues.
