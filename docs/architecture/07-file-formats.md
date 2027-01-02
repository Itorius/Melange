# 07 File formats

## Native files

| File | Extension | Content |
|---|---|---|
| Project | `.mproj` | List of sheets, the models file, the part files, simulation profiles and the active one, preferred simulator, plot layouts, named expressions, links to other result files |
| Schematic sheet | `.msch` | One sheet: parameters, couplings between inductors, components, wires, labels, ports, bus taps, texts, directives |
| Models | `library/models.lib` | The project's own `.model` and `.subckt` definitions, as plain SPICE text |
| Part | `library/parts/*.mpart` | A part made in the part editor, or the project's copy of an imported one: reference, netlist template, pins, parameters, its symbol (as in an `.msym`) and its model, one string per line of SPICE text or Verilog-A source |
| Code | `library/code/*.cpp`, `*.v`, `*.sv` | The sources of the code blocks, and the headers they include, as plain files that any editor can change. Melange writes `melange.h` beside those in C++ |
| Symbol | `.msym` | Graphics + pins for one symbol. Used for `melange-basic` |
| Run data | `.melange/` folder | Runs and their results. Not for version control |

A project is a folder:

```
MyFilter/
  MyFilter.mproj
  sheets/
    top.msch
    opamp_stage.msch
  library/
    models.lib             only when the project has models
    parts/                 only when the project keeps parts
      lm358.mpart
    code/                  only when the project has code blocks
      pwm.cpp
  .melange/                not for version control
    runs/...
```

One file per sheet keeps diffs and merges local.

The window layout and other settings belong to the user, not to the project ([11](11-design-system.md#user-settings)). So do autosaves, which
are in the user's own folder (`AppFolders.State`).

## Encoding rules

- **JSON**, UTF-8, LF, pretty-printed, written with `System.Text.Json`.
- **Stable output**: collections sorted by `ObjectId`, properties in a fixed order,
  no floating-point coordinates (integers only), no timestamps in content files.
  Saving an unchanged document produces byte-identical output.
- **Versioned**: every file has `"format": "melange.schematic"`, `"version": N`.
  Loading runs a chain of migrations `vN -> vN+1` on the JSON DOM before
  deserializing. A newer version than the app knows is opened read-only with a warning.
- Version 2 of the sheet has parameters and version 3 couplings, version 2 of the project has models, version 3 parts and
  version 4 transfer functions and S-parameters. A file without them is still written as the older version. A Melange that knows only that one opens the others read-only, instead of simulating without them.
- Version 2 of a part file has the source of a Verilog-A model (`verilogA`). Its files can only have relative paths inside the model.
- A part file that is missing or cannot be read keeps the project from opening, like a sheet. Its template can only be the line of one
  part, so that it cannot bring other statements into the netlist.
- Parameters and models that a project has as directives move out of them when it is opened
  ([03](03-schematic-model.md#parameters-and-models)). The files change with the next save.
- Files are replaced only when all of them could be written.
- Paths of sheets, parts and the models file are relative to the project folder and cannot leave it. Result files elsewhere have full paths.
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
      "definition": "melange-basic:resistor",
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

A sheet with bus taps has them in `taps`, each with its end on the bus, its end on the wire, and the nets it takes, which are left
out when the label of the wire says it: `{ "id": "...", "bus": [64, 64], "net": [80, 80], "nets": "3" }`. Files with a bus have
version 4, so that an older Melange does not open them and take a bus for one net. Others keep the version they had.

## Netlists and results

Netlists (`.net`) and raw files (`.raw`) are artifacts of a run
and live in run folders ([05](05-simulators.md)). They are never the source of truth.

## Import and export

| Direction | Format | Notes |
|---|---|---|
| Import | LTspice `.asc` | Becomes a project. Symbols are read from the user's LTspice, see [03](03-schematic-model.md#component-library-sources) |
| Import | SPICE models (`.lib`, `.sub`, `.mod`, ...) | Become parts in the library, see [03](03-schematic-model.md#imported-model-files) |
| Export | Netlist | `melange netlist`, or *Open netlist* on a run in the Project pane |
| Export | LTspice `.asc` | Hands a design to LTspice users |
| Export | Schematics | PDF, SVG, PNG |
| Export | Plots | CSV, PNG, SVG, PDF |
| Export | S-parameters | Touchstone (`.s1p`, `.s2p`, ...), also with `melange touchstone` |

Not built: simulating a SPICE netlist without a schematic, and importing QSPICE schematics or KiCad symbols.

### LTspice `.asc` import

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
  need them declared on the sheet; the import adds them there. Analyses on such a sheet stay as comments.
- `K` lines become couplings of the inductors on the sheet, `.param` lines its parameters, and `.model` and `.subckt` texts the project's models
  ([03](03-schematic-model.md#parameters-and-models)).
- Each analysis becomes a profile, also one that was switched off (LTspice keeps those as
  comments). `.step` lines go to every profile and `.meas` lines to the profiles of their analysis,
  when a profile can hold them; otherwise they stay on the sheet as directives. An analysis
  Melange cannot run stays as a comment, so it does not get in the way of the profile's.
- A stretch of wire that runs from one pin of a part straight to another of its pins is left out, as LTspice does; it
  would short the part.
- A flag such as `D[7:0]` is the label of a [bus](03-schematic-model.md#buses), and `BUSTAP` a tap without a number: the label of its wire
  says which net it is. Without a label, LTspice takes a wire at a bus pin for one net that shorts all nets of the pin; the
  report says where.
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
- LTspice has no other place for parameters, couplings and models, so they become directives on the schematic.
- The active profile becomes directives. Other profiles become comments, as LTspice keeps analyses that are switched off,
  so that importing the file gives the profiles back.
- LTspice has one top sheet: several go below each other. Names of nets stay those of Melange's netlist, and a net
  without a label gets one when a directive mentions it.
- Every bus gets a label, as LTspice shorts the nets of one without: a numbered bus is called `bus1[3:0]`. So do the
  wires of bus taps.
- The models of imported parts go into `<name>-models.lib`, which the schematic loads. Encrypted ones are copied as they are.
- Not carried over, and reported: tolerances, [function blocks](04-netlisting.md#function-blocks), [logic parts](04-netlisting.md#logic-parts), an [ADC and a DAC](04-netlisting.md#adc-and-dac), and parts that are in no library.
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
