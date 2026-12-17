# 09 Open questions

Decisions that change scope or direction and belong to the project owner. Each has
a recommendation that the rest of the plan currently assumes.

## Product scope

1. **Target platforms.** Windows only, or Windows + Linux + macOS?
   *Recommendation:* cross-platform via Avalonia. It costs little up front, and
   ngspice users on Linux/macOS are a natural audience. If Windows-only, WPF becomes
   a reasonable alternative ([01](01-ui-framework.md)).

2. **First simulator.** Which engine must work first?
   *Recommendation:* ngspice (open source, scriptable, shared library, runs
   everywhere, can be tested in CI), then LTspice, then QSPICE.

3. **Interop depth with LTspice/QSPICE.** Import only, or also export back to
   `.asc`? Is full round-trip ever a goal?
   *Recommendation:* LTspice `.asc` import early, no export in v1, no round-trip.

4. **Netlist-only workflow.** Should users be able to open an existing `.cir` and
   simulate/plot it without a schematic?
   *Recommendation:* yes, it's cheap given the headless pipeline and useful on day one.

## Licensing

5. **Melange's own licence** (open source? which licence?). This constrains
   dependencies and whether ngspice can be bundled.

6. **Bundling ngspice.** ngspice is mostly BSD-licensed, but some components have
   other licences. Bundling the shared library needs a licence review. Otherwise,
   users point Melange at their own install.

7. **Component and model libraries.** LTspice's and QSPICE's symbol/model
   libraries are vendor-copyrighted: Melange can *use* them from the user's install
   at runtime, but should not redistribute them. Options for a shipped library:
   draw our own basic set, or derive from KiCad's symbol library (CC-BY-SA with an
   exception; check terms).
   *Recommendation:* own minimal library for M3, read vendor libraries from the
   user's installation where available.

## Technical

8. **Runtime version.** .NET 10 (LTS, until Nov 2028) vs .NET 11 (STS).
   *Recommendation:* .NET 10.

9. **Waveform plotting.** Custom control vs ScottPlot.
   *Recommendation:* custom control on a UI-free decimation engine. ScottPlot is
   the fallback if speed of delivery matters more.

10. **Project file shape.** Folder with one file per sheet vs a single-file project.
    *Recommendation:* folder ([07](07-file-formats.md)).

11. **Parameter sweeps on ngspice.** Orchestrate N runs from Melange (simple,
    parallelisable, uniform results) vs generate `.control` scripts (single run,
    ngspice-specific).
    *Recommendation:* orchestrate from Melange.

12. **LTspice on Linux via Wine.** Support detection and launching through Wine?
    *Recommendation:* later, as a user-configured command prefix.

13. **Default for LTspice waveform compression.** Exact data (`plotwinsize=0`,
    bigger files) vs LTspice's default lossy compression.
    *Recommendation:* exact by default, toggle per profile.

## Process

14. **GitHub repository.** The local repo has no remote yet. Once the plan is
    approved, create the GitHub repository, then split M0 and M1 into issues.
