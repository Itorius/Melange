# 04 Netlist generation

## Pipeline

```mermaid
flowchart LR
    S[Snapshot] --> E[ERC]
    S --> C[Connectivity]
    C --> EL[Elaboration]
    L[Library + model index] --> EL
    P[Simulation profile] --> EL
    EL --> IR[Netlist IR]
    IR --> V[Dialect validation]
    V --> W[Dialect writer]
    W --> T[Netlist text]
    W --> SM[Source map]
    E & V --> D[Diagnostics]
```

1. **Connectivity** gives nets per sheet ([03](03-schematic-model.md)).
2. **Elaboration** resolves each instance to its definition, evaluates templates,
   collects required `.include`/`.lib` lines, turns child sheets into subcircuits,
   and adds the analysis, sweep, save and measurement statements from the selected
   simulation profile.
3. The result is a **simulator-neutral IR**.
4. **Dialect validation** checks the IR against the backend's capabilities (for
   example "noise analysis not supported" or "this B-source syntax is LTspice-only").
5. A **dialect writer** prints the IR as text for one simulator and records the
   **source map**.

All steps are pure functions of their inputs, run on a background thread, and are
covered by golden-file tests.

## Netlist IR

```text
NetlistDocument
  Title
  Includes        [ Include(path, kind: include | lib, section?) ]
  Parameters      [ Param(name, expr) ]
  Models          [ ModelCard(name, type, params) ]          inline .model
  Subcircuits     [ Subckt(name, ports, params, body: [Element]) ]
  Elements        [ Element(kind/prefix, name, nodes, value?, model?, params, origin) ]
  Analyses        [ Op | Dc | Ac | Tran | Noise | ... ]     from Melange.Analysis
  Sweeps          [ Step(param, list | lin | dec | oct) ]   parameter sweeps
  Saves           [ Save(vector) ]
  Measures        [ Measure(name, analysis, expression) ]
  Options         [ Option(name, value) ]
  RawDirectives   [ Raw(text, dialect?, origin) ]           escape hatch
```

`origin` on every node is the `ObjectId` (and sheet path) that produced it.

### Sheets used as blocks

- One `.subckt <name> <nodes> params: <defaults>` per sheet, after the top-level elements,
  and an `X` line per block with only the values given on that block.
- Directives that concern the whole simulation (`.options`, `.save`, `.meas`, analyses, ...) are
  written at the top level, because LTspice rejects them inside a `.subckt`. Others
  (`.model`, `.param`, `.ic`, ...) stay in the block.
- Nets with a global label are listed in `.global`.
- A `.subckt` line cannot join two of its nodes, or join one to ground or a global net. When a
  sheet does that, the netlister asks for the same connection outside the block.
- LTspice saves nothing inside a subcircuit by default, and its wildcards stop at a `:`. Unless the
  profile or a directive chooses what to save, the LTspice dialect writes one `.save` line for the top level and one
  per block, so that everything inside can be probed.

## Analysis model (`Melange.Analysis`)

A **simulation profile** is a named, saved configuration: one primary analysis plus
options, sweeps, saves and measurements. A project can hold several profiles
("Startup transient", "Loop gain AC"); the user picks one when running.

Analyses are typed records with units, not strings:
`Tran(stop: 1ms, step?: 1us, start?: 0, maxStep?, uic: bool, startup: bool)`,
`Ac(sweep: Dec(points: 100), start: 1Hz, stop: 10MHz)`,
`Noise(output: V(out), source: V1, sweep, points, start, stop)`, and so on. The frequencies of `Ac` and `Noise` can also
be a list. A DC sweep has one source: the outer sources of a nested one are sweeps of the profile, which is the same
circuit run in the same order (LTspice gives identical results). The UI binds forms
to these records; the writers print them per dialect. Users who need something
exotic use a raw directive, which is shown with a warning badge when the selected
simulator differs from the one it was written for.

### Tolerance runs (built in M10)

A profile with `ToleranceSettings` repeats its analysis with the values of resistors, capacitors and inductors moved
within their tolerances: Monte Carlo (random values) or worst case (every combination of limits, for up to 10 parts).
A part has its own tolerance (`tol`, in percent; `tol=` in the extra parameters of a library part), else the profile's for
its kind. It cannot be combined with sweeps.

Melange chooses the values, not the simulator (`ToleranceRuns` in the IR): from a seed saved in the profile, the
part's name and the run number, with a generator of its own. So a run can be repeated, adding a part or more runs
leaves the other values as they were, and the values can be shown. Run 0 is nominal. In LTspice the run number is
stepped, a `table()` per part gives its deviation in each run, and its value is multiplied by it:

```spice
R1 in out {(1k)*(1+melange_tol_R1)}
.step param melange_run 0 100 1
.param melange_tol_R1={table(melange_run,0,0,1,0.0091927,2,0.0041191, ...)}
```

A part inside a block gets its deviation through a parameter of the `.subckt`, so every use of the block varies on its own.

## Dialects

Each simulator package provides an `INetlistDialect`:

```csharp
public interface INetlistDialect
{
    string Id { get; }                                   // "ngspice", "ltspice", "qspice"
    DialectCapabilities Capabilities { get; }
    IEnumerable<Diagnostic> Validate(NetlistDocument doc);
    NetlistArtifact Write(NetlistDocument doc, NetlistWriteOptions options);
}

public sealed record NetlistArtifact(
    string Text, string FileExtension, SourceMap SourceMap, IReadOnlyList<Diagnostic> Diagnostics);
```

Known differences the writers must handle (non-exhaustive, to be verified against
each simulator's documentation and with golden files):

| Topic | ngspice | LTspice | QSPICE |
|---|---|---|---|
| Parameter sweeps | No `.step`; Melange orchestrates multiple runs or emits a `.control` loop | Native `.step` | Native `.step` |
| Measurements | `.meas` (and `meas` in `.control`) | `.meas`, results in `.log` | `.meas`, post-processed |
| Name case | Lower-cases vectors | Preserves | Preserves |
| Instance extras | Standard SPICE3 | `Rser`, `Cpar`, `Rpar` on L/C/V | Own extensions |
| Behavioural sources | `B` with ngspice functions | `B` with LTspice functions | `B` and own devices (C++/Verilog blocks) |
| Waveform compression | n/a | On by default, `.options plotwinsize=0` turns it off | n/a |
| Output file | `-r file.raw` | `<netlist>.raw` | `<netlist>.qraw` |

The neutral IR models the common subset; per-dialect templates and raw directives
cover the rest. When a profile needs something a dialect cannot express (for
example `.step` on ngspice), the dialect either rewrites it (orchestrated sweep) or
reports a clear diagnostic. It never silently drops it.

## Name sanitization

Designators and net names are mapped to legal SPICE identifiers per dialect
(reserved names, case, characters like `/` and spaces, hierarchical separators).
A net name the simulator takes as it is stays unchanged (LTspice takes `+V` and `$G_VDD`), so
expressions and directives that use it keep working.
The mapping is recorded in the source map so the UI always shows the user's names.

## Source map

```text
SourceMap
  Lines      : line number   -> origin (object, sheet)
  Elements   : spice path    -> component, block path, display name
  Nodes      : spice path    -> net, block path, display name
```

A path is `X1:X2:R1`: block names, then the name inside, which is also how LTspice names
vectors. A sheet used twice appears once per block. The map also works the other way, from a block path
and a net or component to its name; a net at a port maps to the node outside, since
the simulator has no other.

Used to (a) turn simulator errors like `line 14: unknown model 2N3904X` into a
diagnostic on the right component, and (b) translate result vectors `V(n003)`,
`I(R1)`, `V(x1:out)` back to schematic nets and parts for cross-probing and for
user-facing trace names.

## Decisions

- *Proposed:* neutral IR + per-simulator dialect writers; capabilities checked before writing.
- *Proposed:* parameter sweeps are part of the profile; dialects either use native
  `.step` or Melange orchestrates multiple runs.
- *Proposed:* raw directives are allowed but tagged with their dialect and flagged
  when the chosen simulator differs.
