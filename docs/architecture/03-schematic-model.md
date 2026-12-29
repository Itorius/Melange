# 03 Schematic data model

## Overview

```mermaid
classDiagram
    class Project {
        ProjectId Id
        ImmutableList~SheetRef~ Sheets
        ImmutableList~LibraryRef~ Libraries
        ImmutableList~SimulationProfile~ Profiles
        SimulatorPreferences Simulators
    }
    class Sheet {
        SheetId Id
        string Name
        ImmutableDictionary~ObjectId,ComponentInstance~ Components
        ImmutableDictionary~ObjectId,Wire~ Wires
        ImmutableDictionary~ObjectId,NetLabel~ Labels
        ImmutableDictionary~ObjectId,Port~ Ports
        ImmutableDictionary~ObjectId,TextItem~ Texts
        ImmutableDictionary~ObjectId,Directive~ Directives
    }
    class ComponentInstance {
        ObjectId Id
        ComponentRef Definition
        string Designator
        GridPoint Position
        Orientation Orientation
        PropertyBag Properties
        DialectOverrides Overrides
    }
    class Wire {
        ObjectId Id
        GridPoint A
        GridPoint B
    }
    class NetLabel {
        ObjectId Id
        GridPoint Anchor
        string Name
        LabelScope Scope
        LabelOrigin Origin
        bool Vertical
    }
    Project "1" --> "*" Sheet
    Sheet "1" --> "*" ComponentInstance
    Sheet "1" --> "*" Wire
    Sheet "1" --> "*" NetLabel
```

## Key choices

### Immutable snapshots

The document is a tree of C# `record`s over `System.Collections.Immutable`
collections. An edit is a function `Snapshot -> Snapshot`.

- **Undo/redo** is a stack of snapshots (structural sharing keeps it cheap); each
  entry stores the snapshot and a human-readable label ("Move 3 items").
- **Background work** (netlisting, ERC, autosave) gets a snapshot and cannot race.
- **Change notification**: the editor service diffs old and new snapshots by
  `ObjectId` to update the spatial index and the view models incrementally.
- Edits are expressed as small operations (`AddComponent`, `MoveObjects`,
  `SetProperty`, `ConnectWire`, ...) so they can be logged, merged
  (consecutive drags become one undo step) and tested in isolation.

Trade-off: more allocation than a mutable model, irrelevant at schematic sizes
(thousands, not millions, of objects).

### Integer grid coordinates

`GridPoint` is a pair of `int`s in fine "base units" (proposed: 1 unit = 1/16 of
the default snap grid). Integer coordinates make connectivity exact: two pins connect
when their coordinates are equal, not "within epsilon". Orientation is one of eight
values (4 rotations x mirror), applied as an integer transform.

### Stable ids

Every object has an `ObjectId` (ULID string, sortable, generated once). Ids make
diffs, source maps, cross-probing, and copy/paste between sheets reliable.
Designators (`R1`) are user-visible names, kept unique by an annotator, but are
not identities.

## Connectivity (net extraction)

Computed on demand from a snapshot, cached per snapshot:

1. Collect connection points: wire endpoints, pin positions (after the
   instance transform), label anchors, port anchors.
2. Union-find over points: each wire unites its endpoints; an endpoint lying on
   the interior of another wire segment creates a T-junction and unites too
   (crossing wires without an endpoint do **not** connect, as in LTspice).
3. Labels with the same name unite their groups (scope: sheet-local or global).
4. Ground symbol and global nets (`0`, `GND`) map to SPICE node `0`.
5. Assign net names by priority: explicit label > port > global > auto (`N001`...).
   Auto names are stable across edits where possible (derived from the lowest
   ObjectId in the net) so plots don't lose their traces after a small edit.

A rename (`RenameNet`) takes the other labels and ports along that are joined by the name, unless the user says not to.
`NameChange` in `Melange.Application`, which a part's new designator goes through too, compares the nets and parts before
and after by their keys, and changes what refers to them by name in the same undo step: measurements, swept sources, a
noise analysis's output and source, saved signals, directives, and expressions in part
values. Named expressions and plot layouts are not undo steps; the session changes them along with it, and back. When
another net or part still has the old name, what refers to it is left alone. The Inspector can also
change just the name, for one rename at a time.

Output: `Connectivity { Nets, PinToNet, NetToObjects }`, used by the netlister, ERC,
highlighting and cross-probing. Junction dots are drawn from this data; they are
not stored.

## Hierarchy

- A *hierarchical block* is a component whose definition points at another sheet;
  the child sheet's `Port`s become the block's pins.
  Its reference is `sheet:<sheet id>`, and `BlockCatalog` (in `Melange.Netlist`) makes the
  definition and the symbol from the sheet, so nothing about the block is copied.
- Each port stores where its pin sits on the block's symbol. Adding, removing or renaming
  another port therefore never moves a pin off its wires. A port without a stored place gets
  one: inputs and bidirectional ports on the left, outputs on the right.
- The block's parameters are the plain numbers in the sheet's `.param` directives
  (`.param R=1k`). A block gives other values in its properties. A `.param` with an
  expression is computed inside the block.
- Sheets no block uses are the top level and simulate together, sharing designators and
  net names per connectivity above. A sheet used as a block has its own.
- In the editor, the strip above the canvas has the sheets. **H** places a port, *Place as block* places
  a sheet, a double click opens a block and **Alt+Up** goes back. A sheet two blocks use is one
  sheet; the editor remembers the block it was opened through (`BlockPath`), because the
  results differ.
- Ground and global labels are the same net on every sheet, blocks included.
- Netlisting emits each child sheet once as a `.subckt` and instantiates it with
  `X` lines, rather than flattening ([04](04-netlisting.md)).
- Checks: a block whose sheet is missing, a sheet that contains itself, a value for a
  parameter the sheet does not have, and a wire that ends where a block no longer has a pin.

## Components and the library

A placed `ComponentInstance` references a **component definition** from the
library (`Melange.Library`):

```text
ComponentDefinition
  Id              "melange.passive.resistor"
  Symbol          SymbolRef (graphics + pins)
  SpicePrefix     'R'
  PinOrder        [ "1", "2" ]                 -> SPICE node order
  Parameters      [ value: Resistance (required), tc1, tc2, m ... ] with types/units
  Template        "{prefix}{ref} {nodes} {value} {?tc1:tc1={tc1}}"
  DialectTemplates  { ltspice: "...", qspice: "..." }    optional overrides
  ModelBinding    none | .model name | .subckt name (+ library file)
```

- **Symbols** are vector graphics (lines, arcs, rects, text) plus pins with
  names, numbers and positions. Melange's own format is JSON ([07](07-file-formats.md));
  LTspice `.asy` symbols are read directly (see below).
- **Model index**: the library scans configured `.lib`/`.mod`/`.sub` files and
  indexes `.model` and `.subckt` names with their pin lists, so the UI can offer a
  model picker and the netlister knows which `.include`/`.lib` lines to emit.
- **Parameter values** are stored as entered (strings), parsed by `Melange.Core`'s
  engineering-notation parser (`4k7`, `1meg`, `10u`, `{Rload*2}`) for validation
  and display. Expressions in braces are passed through to the simulator.
- **Per-dialect overrides** let one instance carry simulator-specific extras (e.g.
  LTspice `Rser=` on a capacitor) without polluting the neutral model.

## Component library sources

Owner decision: use the LTspice library, unless open libraries are available.
The library is therefore an aggregation of **library sources** behind one interface:

```csharp
public interface ILibrarySource
{
    string Id { get; }                         // "ltspice", "melange-basic", "project"
    LibraryLicence Licence { get; }            // shown in the UI; drives what may be copied into projects
    IAsyncEnumerable<ComponentDefinition> EnumerateAsync(CancellationToken ct);
    IModelIndex Models { get; }                // .model / .subckt names and pins
}
```

| Source | Content | Shipped with Melange? |
|---|---|---|
| `melange-basic` | Small open library drawn by us: R, L, C, K, V/I sources (DC, pulse, sine, PWL, AC), E/F/G/H, B, diode, BJT, MOSFET, JFET, switch, ideal opamp subckt, ground, ports | Yes (same licence as Melange) |
| `ltspice` | Read **in place** from the user's LTspice installation: symbols (`lib/sym/**/*.asy`), standard component databases (`lib/cmp/standard.*`), models and subcircuits (`lib/sub`, vendor `.lib` files) | No, never copied or redistributed |
| `models` | Parts made of the SPICE model files (`.lib`, `.sub`, `.mod`, ...) and folders listed in the settings, read **in place** | No, manufacturers' files keep their own licences |
| Open libraries (candidates) | KiCad's simulation symbols (CC-BY-SA 4.0 with a design exception), vendor-published SPICE models that allow redistribution | Not in v1 (owner decision); revisit after the LTspice milestones |
| `project` | Project-local symbols, components and models in the project folder | n/a |

Notes:

- LTspice `.asy` symbols carry the attributes Melange needs to build a
  `ComponentDefinition` automatically: `Prefix`, `SpiceModel`, `Value`, `Value2`,
  `SpiceLine`, `SpiceLine2`, `ModelFile`, and the `SpiceOrder` of each pin. So the
  LTspice library maps onto the component model without hand-written definitions.
- The value of an LTspice resistor, capacitor or inductor can also be an equation (`R=V(a)*2`) or the settings of a
  magnetic core (`Hc=16 Bs=.44 Br=.10`), which are written as typed. Such a part has no tolerance.
- The names of a symbol's pins are drawn where its `PIN` lines put them, and not at all for
  `NONE`. A leading underscore (`_FAULT`) is LTspice's way to write a line over the name.
- Whatever a symbol's outlines enclose is filled with the sheet's background, so the grid does not
  show through a part. LTspice draws most bodies with separate lines and arcs, so the canvas works
  out the enclosed area from all of them together. Wires are drawn over parts, never hidden by one.
- Where parts overlap, the newest is on top and each is drawn as a whole: its body hides the pins and
  text of the parts under it. The part being placed is on top of all placed parts.
- The LTspice library path differs between versions (recent versions keep it under
  the user's local app data, older ones under Documents; the user can also add search
  paths). The LTspice backend's detection reports it, and Settings can override it.
- Parsing of LTspice files (`.asy`, `.asc`, `cmp` databases) lives in one place,
  `Melange.Formats.LTspice`, shared by the library source and the `.asc` importer.
- `melange-basic` guarantees that Melange works (and its tests run) without LTspice.
  When both libraries offer a part, the UI shows both, with the source as a badge.
- The Library pane lists every part under its category. Basic parts of all sources share
  the categories of `PartCategories` (by SPICE prefix) and start expanded; other parts go by
  the first two folders of their path (`OpAmps`, `Contrib/Wurth`) and start collapsed.
- A schematic stores a reference (`ltspice:res`, `melange-basic:resistor`), never a copy
  of vendor symbol graphics. Opening a project on a machine without LTspice shows
  placeholder boxes with pins and a "library missing" diagnostic, but netlisting
  still works for primitives because the instance keeps its prefix and parameters.
- Models written in LTspice syntax may not work on other simulators. ngspice has an
  LTspice compatibility mode (`ngbehavior=lt`) that its dialect turns on when an
  LTspice model library is used; anything else is reported by dialect validation.

### Imported model files

*Settings > Model libraries* lists model files and folders of them (`UserSettings.ModelLibraries`). *File > Import SPICE model
file*, the button beside the Library pane's search, or dropping a file or folder on the window add to that list. The files
stay where they are and are read at every start; the whole KiCad Spice Library, 2,000 files with 60,000 parts, takes about
three seconds in the background. `Melange.Application.Models.ImportedModels` makes the parts:

- Every subcircuit and every diode or transistor model is a part, `models:<file>/<name>`, with the path in the listed folder
  before the file. Parts that others in the file are made of go under *Building blocks*.
- When a part is not at its path, the first file of the same name that has it is used, as folders differ between computers.
- Files that a model file includes are read too, by paths relative to it. Absolute paths are not followed.
- Pin names come from the `.subckt` line. When that has only numbers, they come from the comments next to it
  (`NodeLabels`); without such comments the pins stay numbers.
- Op amps, transistors and diodes are drawn as such when their pins, and the polarity of the first transistor, are known.
  Everything else is a box with named pins.
- Only LTspice can read a file that is encrypted for it. When the comments at its top have the `.subckt` line, as Toshiba's
  do, the part can be placed, and the netlist loads the whole file. Other encrypted files are refused.
- What LTspice cannot run is left out and reported: parts encrypted for PSpice, PSpice's digital parts, parts without `.ends`.
- LTspice stops at a subcircuit or model that is defined twice, and manufacturers reuse names between files. So the netlist
  has the text of each part that is used, once, with the building blocks it needs inside its own `.subckt`. Checked
  with LTspice 26.2.1.
- Two parts of the same name from different files still clash when one circuit uses both, and LTspice says so.
- The files belong to the user, not to the project: on another computer they have to be listed in its settings too.

## ERC (electrical rules check)

Run before netlisting and live in the editor: no ground, floating nets, unconnected
pins, duplicate designators, missing required parameters, missing models, label
names that collide with SPICE reserved names. Results are `Diagnostic`s pointing at
`ObjectId`s, so the editor can highlight them.

## Decisions

- *Proposed:* immutable record-based model with snapshot undo.
- *Proposed:* integer grid coordinates; connectivity by exact coordinates and union-find.
- *Proposed:* hierarchy emitted as `.subckt`, not flattened.
- *Proposed:* component definition = symbol + SPICE template + parameter schema,
  with optional per-dialect templates.
- *Decided (owner):* the LTspice library is used from the user's install. *Proposed:* a
  small own open library (`melange-basic`) ships with Melange, and open libraries are
  added as further sources.
