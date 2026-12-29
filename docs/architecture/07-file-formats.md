# 07 File formats

## Native files

| File | Extension (proposed) | Content |
|---|---|---|
| Project | `.mproj` | Sheet list, library references, simulation profiles, simulator preferences, plot layouts, named expressions |
| Schematic sheet | `.msch` | One sheet: components, wires, labels, ports, texts, directives |
| Symbol | `.msym` | Graphics + pins for one symbol |
| Component library | `.mlib` | Component definitions (symbol ref, SPICE template, parameter schema) |
| Per-user state | `.melange/` folder | Run folders, caches, window layout. Not versioned (gitignored) |
| Simulator catalog | `simulators.json` | Download sources for simulators ([05](05-simulators.md#provisioning-downloading-simulators-from-settings)). Lives in the Melange repo, not in projects |

A project is a folder:

```
MyFilter/
  MyFilter.mproj
  sheets/
    top.msch
    opamp_stage.msch
  lib/                     project-local symbols, components, SPICE models
    my_opamp.msym
    my_parts.mlib
    models/tl072.lib
  .melange/                per-user, gitignored
    runs/...
    cache/...
```

Proposed rationale: one file per sheet keeps diffs and merges local, and a folder
holds project-local models naturally. The alternative, a single-file project, is
easier to email but worse in git; see [09](09-open-questions.md).

## Encoding rules

- **JSON**, UTF-8, LF, pretty-printed, via `System.Text.Json` source generation.
- **Stable output**: collections sorted by `ObjectId`, properties in a fixed order,
  no floating-point coordinates (integers only), no timestamps in content files.
  Saving an unchanged document produces byte-identical output.
- **Versioned**: every file has `"format": "melange.schematic"`, `"version": N`.
  Loading runs a chain of migrations `vN -> vN+1` on the JSON DOM before
  deserializing. Older versions stay readable forever; a newer version than the
  app knows is opened read-only with a warning.
- Paths inside files are relative to the project folder.
- Unknown properties are preserved on round trip (extension data), so a file
  edited by a newer version is not silently stripped by an older one.

Example (abridged):

```json
{
  "format": "melange.schematic",
  "version": 1,
  "id": "01JFX5T2M8Q7Z3K1R4V6N9B2C0",
  "name": "top",
  "components": [
    {
      "id": "01JFX5V0A1B2C3D4E5F6G7H8J9",
      "definition": "melange.passive.resistor",
      "designator": "R1",
      "position": [320, 160],
      "orientation": "R90",
      "properties": { "value": "4k7" }
    }
  ],
  "wires": [
    { "id": "01JFX5W...", "a": [320, 128], "b": [480, 128] }
  ],
  "labels": [
    { "id": "01JFX5X...", "anchor": [480, 128], "name": "out", "scope": "sheet" }
  ]
}
```

A label can also have an `origin`, the point of its name that sits on the anchor (`left`, `bottom`, `top-right`,
`center` and so on), and `"vertical": true` when it reads from bottom to top. Both are left out for the usual
`bottom-left` and horizontal.

## Netlists and results

Netlists (`.cir`/`.net`) and raw files (`.raw`/`.qraw`) are artifacts of a run
and live in run folders ([05](05-simulators.md)). They are never the source of truth.

## Import and export

| Direction | Format | Priority | Notes |
|---|---|---|---|
| Import | LTspice `.asc` | High | Large body of existing circuits and examples. Text format, well understood by the community. Symbols resolve to the `ltspice` library source, read from the user's install (`.asy` files are read in place, not converted, see [03](03-schematic-model.md#component-library-sources)). Some features (e.g. some attribute visibility, unusual symbols) map imperfectly; import reports what it skipped |
| Import | SPICE models (`.lib`, `.sub`, `.mod`, ...) | Built | Become parts in the library, see [03](03-schematic-model.md#imported-model-files) |
| Import | SPICE netlist (`.cir`) | Medium | Imports as a "netlist-only" design (simulate/plot without a schematic) rather than auto-generated schematics |
| Import | QSPICE `.qsch` | Low | Format to be investigated |
| Import | KiCad symbols | Low | Possible source for a symbol library (licence permitting) |
| Export | Netlist per dialect | High | Already produced by the netlister |
| Export | LTspice `.asc` | Built | Lets users hand a design to LTspice users |
| Export | Schematics | Built | PDF, SVG, PNG |
| Export | Plots | Built | CSV, PNG, SVG, PDF |

### LTspice `.asc` import (built in M7)

*File > Import LTspice schematic*, dropping an `.asc` on the window, or `melange import` make a new
project; the `.asc` is only read. `Melange.IO.Import.AscImporter` does the mapping:

- Coordinates and orientations carry over 1:1. Symbols become `ltspice:` parts, flags become
  grounds, labels and ports.
- LTspice prints `Value`, `Value2`, `SpiceLine` and `SpiceLine2` one after the other, so a line typed in
  one field (`SINE(0 1 1k) AC 1`) is split into the part's fields. SPICE's `1M` becomes `1m`, because
  Melange reads `M` as mega. A waveform spread over the fields (`SINE(` in one, `0 1 1k)` in the next) is put together.
- A part's own `Prefix` counts instead of its symbol's, as in LTspice: a MOSFET symbol with `X` is a subcircuit. It is the
  part's `prefix`, which the Inspector shows only for parts that have one.
- A symbol file of type `BLOCK` without a `Prefix` stands for the schematic with its name. It becomes a block, and
  that schematic a sheet of the project, however often it is used, and so on for the blocks inside. The pins stay where
  the symbol file has them; they are matched to the nets of the sheet by name, as LTspice does. Files are looked for next to
  the schematic, then next to the top one. A schematic that is missing or contains itself is reported and not followed.
- What is set on a block (`SpiceLine` and so on, or the symbol's own values) becomes the block's parameters. LTspice does not
  need them declared on the sheet; the import adds a `.param` line there. Analyses on such a sheet stay as comments.
- Each analysis becomes a profile, also one that was switched off (LTspice keeps those as
  comments). `.step` lines go to every profile and `.meas` lines to the profiles of their analysis,
  when a profile can hold them; otherwise they stay on the sheet as directives. An analysis
  Melange cannot run stays as a comment, so it does not get in the way of the profile's.
- A stretch of wire that runs from one pin of a part straight to another of its pins is left out, as LTspice does; it
  would short the part.
- `.lib`, `.include` and `file=` names next to the schematic become full paths, since runs happen in
  another folder.
- Everything left out or changed is in a report (Problems pane, or the command's error output):
  warnings for what may simulate differently, infos for looks.

### LTspice `.asc` export

*File > Export > Schematic for LTspice* or `melange export` write a schematic that LTspice opens and simulates, with the
files it needs next to it. The project stays as it is. `Melange.Application.Export.LTspiceExport` does the mapping:

- Coordinates and orientations carry over 1:1, and so do wires, labels, ports, text and directives. Grounds become flags.
- `ltspice:` parts keep their LTspice symbol. The pins of Melange's own parts are elsewhere than those of LTspice's stock
  symbols, so each kind gets a symbol file of its own, `melange-resistor.asy` and so on. Their values are what the part's
  netlist line has after its nodes. A prefix that a part has instead of its symbol's stays with it.
- A sheet used as a block becomes a schematic and a symbol of type `BLOCK` with the same pins, `<name>-<block>.asc` and
  `.asy`. The block's parameters go on the symbol and its instances instead of a `.param` line, which would override them.
- The active profile becomes directives. Other profiles become comments, as LTspice keeps analyses that are switched off,
  so that importing the file gives the profiles back.
- LTspice has one top sheet: several go below each other. Names of nets stay those of Melange's netlist, and a net
  without a label gets one when a directive mentions it.
- The models of imported parts go into `<name>-models.lib`, which the schematic loads. Encrypted ones are copied as they are.
- Not carried over, and reported: tolerances, and parts that are in no library.
- The files are in the Windows code page, because LTspice 26 does not open UTF-16 schematics. Characters it lacks are spelled
  out (Ω as Ohm) or replaced, and reported.
- Files next to the schematic that were there before with other contents are only replaced after asking (`--overwrite` on the
  command line).

The tests turn the exported files into a netlist by LTspice's rules and compare it with Melange's own.

### Schematics and plots as pictures

- *File > Export > Schematic as PDF or image*: a PDF has an A4 page for every sheet, SVG and PNG have the sheet that is
  shown. Grid, selection and problem marks are left out.
- *File > Export > Plot as image or PDF*: the plot as it is on screen (view, panes, cursors with their readout), with its
  legend above it.
- Both are always in the colours of the light theme. They use the drawing code of the screen (`Melange.Controls.Export`).

## Decisions

- *Proposed:* folder-based project with one JSON file per sheet.
- *Proposed:* deterministic serialization with explicit format versions and migrations.
- *Proposed:* LTspice `.asc` import is the first interop feature.
