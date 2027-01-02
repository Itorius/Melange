# 03 Schematic data model

## Overview

```mermaid
classDiagram
    class Project {
        string Name
        SchematicDocument Schematic
        ImmutableList~SimulationProfile~ Profiles
        PlotLayouts, Expressions, ResultFiles
        string PreferredSimulator
        SheetPaths
    }
    class SchematicDocument {
        ImmutableList~Sheet~ Sheets
    }
    class Sheet {
        ObjectId Id
        string Name
        ImmutableSortedDictionary~ObjectId,SheetObject~ Objects
    }
    class SheetObject {
        <<abstract>>
        ObjectId Id
    }
    class ComponentInstance {
        ComponentRef Definition
        string Designator
        GridPoint Position
        Orientation Orientation
        PropertyBag Properties
    }
    class Wire {
        GridPoint A
        GridPoint B
    }
    class NetLabel {
        GridPoint Anchor
        string Name
        LabelScope Scope
        LabelOrigin Origin
        bool Vertical
    }
    Project "1" --> "1" SchematicDocument
    SchematicDocument "1" --> "*" Sheet
    Sheet "1" --> "*" SheetObject
    SchematicDocument "1" --> "*" ProjectModel
    SchematicDocument "1" --> "*" ProjectPart
    Sheet "1" --> "*" SheetParameter
    Sheet "1" --> "*" InductorCoupling
    SheetObject <|-- ComponentInstance
    SheetObject <|-- Wire
    SheetObject <|-- NetLabel
```

`Port`, `BusTap`, `TextItem` and `Directive` are sheet objects too. `Project` is in `Melange.IO`, since it is what the files hold; the rest is
in `Melange.Schematic`.

## Key choices

### Immutable snapshots

The document is a tree of C# `record`s over `System.Collections.Immutable`
collections. An edit is a function `Snapshot -> Snapshot`.

- **Undo/redo** (`EditHistory`) is a stack of up to 1000 snapshots; sharing what did not change keeps it cheap. Each entry has
  the edit with a label for the user ("Move 3 items").
- **Background work** (runs, autosave) gets a snapshot and cannot race.
- **Change notification**: `SchematicDiff` compares the old and the new snapshot by `ObjectId`, and the spatial index
  updates only what changed.
- Edits are small records (`AddObjects`, `MoveObjects`, `SetProperty`, `PlaceWires`, `CompositeEdit`, ...) with an `Apply`
  function. Consecutive ones can be merged, so a drag is one undo step, and each is tested in isolation.

Trade-off: more allocation than a mutable model, irrelevant at schematic sizes
(thousands, not millions, of objects).

### Integer grid coordinates

`GridPoint` is a pair of `int`s; the snap grid is 16 units. Integer coordinates make connectivity exact: two pins connect
when their coordinates are equal, not "within epsilon". Orientation is one of eight
values (4 rotations x mirror), applied as an integer transform.

### Stable ids

Every object has an `ObjectId` (a ULID: sortable, generated once). Ids make
diffs, source maps, cross-probing, and copy/paste between sheets reliable.
Designators (`R1`) are user-visible names, not identities. New and pasted parts get a free one, and a check reports duplicates.

## Connectivity (net extraction)

`NetExtractor` computes the nets on demand and caches them per snapshot:

1. Collect connection points: wire endpoints, pin positions (after the
   instance transform), label anchors, port anchors.
2. Union-find over points: each wire unites its endpoints; an endpoint lying on
   the interior of another wire segment creates a T-junction and unites too
   (crossing wires without an endpoint do **not** connect, as in LTspice).
3. Labels with the same name unite their groups (scope: sheet-local or global).
4. Ground symbols, and labels or ports named `0` or `GND`, are SPICE node `0`.
5. Assign net names by priority: label > port > global label > auto (`N001`...). Auto names are numbered in the order
   of the nets' keys (`NetKey`, the net's oldest object), so they survive additions elsewhere. They can shift when an earlier net is
   removed or named.

A rename (`RenameNet`) takes the other labels and ports along that are joined by the name, unless the user says not to.
`NameChange` in `Melange.Application`, which a part's new designator goes through too, compares the nets and parts before
and after by their keys, and changes what refers to them by name in the same undo step: measurements, swept sources, a
noise analysis's and a transfer function's output and source, saved signals, directives, and expressions in part
values. Named expressions and plot layouts are not undo steps; the session changes them along with it, and back. When
another net or part still has the old name, what refers to it is left alone. The Inspector can also
change just the name, for one rename at a time.

### Buses

A wire is a bus when something on it is one: a label or a port with a name such as `D[7:0]`, a tap that takes several nets, or a
pin that is a bus. Nothing is stored in the wire. A bus is only a way to draw several nets: `D[7:0]` is the eight nets
`D[7]` to `D[0]`, and everything after the net extraction works with those.

- A label `D[3]` anywhere on the sheet is the same net as the one in the bus. It is an ordinary name.
- A `BusTap` (**U**) has an end on the bus and one on a wire, and takes one net (`3`) or several (`7:4`) off it. A tap without
  a number, as LTspice has them, is only drawn: the label of its wire says which net it is, and a check says when that is no net of the bus.
- Two buses on one wire are joined net by net in the order of their names, whatever the numbers, as in LTspice: `D[7:0]` on a pin `A[0:7]` gives
  `A[0]` the net `D[7]`.
- A single net directly on a bus, or a bus with another number of nets, is an error on the label, pin or tap
  (`connectivity.bus-width`, `connectivity.bus-tap`), and it is not joined. LTspice says nothing and leaves nets out.
- A bus has up to 256 nets. When nothing names them, as between two pins that are buses, they are numbered like other nets.
- `NetKey` has the number in the brackets too, so a net is found again after its bus got another name or range. A rename of
  `D[7:0]` also renames `D[3]` and `D[7:4]`.

`SheetBuses` tells the canvas and the tools which wires are buses. It goes by the same things as `NetExtractor`.

The result, `ConnectivityResult`, has the nets, the net of each pin and the nets of each object, and for a bus (`BusOf`) its nets in order. The netlister, the checks,
highlighting and cross-probing use it. Junction dots are drawn from this data; they are
not stored.

## Parameters and models

Neither is text on the schematic.

- A **parameter** (`SheetParameter`) belongs to a sheet: a name, a value and what it is for. The value is a number in
  Melange's notation (`1M` is mega, as in part values) or an expression. The Inspector lists those of the sheet when nothing
  is selected.
- A **model** (`ProjectModel`), a `.model` or a `.subckt`, belongs to the project and every sheet can use it. It stays SPICE
  text. The Library pane lists them with the *Project parts*, to edit and delete.
  The Inspector offers them for the `model` of a part, and its pencil opens the one the part has or writes a new one for it.
- Values that use parameters are worked out before a run, for the Inspector and the preview of a waveform: `ParameterScope` has
  the parameters that the shown sheet can use, as the block it was opened through sets them, and `ScalarExpression` the
  arithmetic that every simulator reads the same way. The simulator still gets the expression as it is written, and what
  Melange cannot work out is shown as an expression. The shown value is rounded to 2 decimals. Value fields suggest the parameters while typing.
- `MoveDefinitions` takes such lines out of directives: when an older project is opened, when an LTspice schematic is imported,
  and when someone places a directive with them. The circuit stays the same. A line that cannot move without changing it stays a
  directive, which still works: a second definition of a name, a function, and a model on a sheet used as a block that uses the
  block's parameters or whose name means something else on another sheet.

## Coupled inductors

- A **coupling** (`InductorCoupling`) belongs to a sheet: a name (`K1`), two or more inductors of that sheet and a coefficient k
  from -1 to 1 or an expression. Every two of the inductors are coupled by the same k, so M = k√(L1·L2). Windings that are coupled
  differently get a coupling for every two of them.
- It has the ids of the inductors, so renaming one needs nothing. `Sheet.Without` takes a deleted inductor out, and the coupling goes when
  one is left. Copies of coupled inductors are coupled to each other.
- The Inspector has the couplings of a selected inductor, those between several selected ones, and all of the sheet when nothing is selected. It
  shows M when the inductances are known.
- The first pin of an inductor is its dotted end. Coupled inductors show the dot on the schematic, unless their symbol has one, as LTspice's
  `ind2`. A negative coefficient does not move it.
- `MoveDefinitions` makes couplings of `K` lines too, for the inductors of the sheet the directive is on. One that couples
  inductors of several sheets stays a directive.
- Checks: an inductor that is not there, another kind of part, and two inductors that are coupled twice.

## Hierarchy

- A *hierarchical block* is a component whose definition points at another sheet;
  the child sheet's `Port`s become the block's pins.
  Its reference is `sheet:<sheet id>`, and `BlockCatalog` (in `Melange.Netlist`) makes the
  definition and the symbol from the sheet, so nothing about the block is copied.
- Each port stores where its pin sits on the block's symbol. Adding, removing or renaming
  another port therefore never moves a pin off its wires. A port without a stored place gets
  one: inputs and bidirectional ports on the left, outputs on the right.
- A port with the name of a bus is one pin on the symbol and one node for each net in the netlist. The definition has a pin
  for each of them, all at one place, with the net of the bus it is (`PinDefinition.Bus`).
- The block's parameters are the sheet's parameters that are plain numbers. A block gives other
  values in its properties. A parameter with an expression is computed inside the block.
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
  Reference         "melange-basic:capacitor"     source and name, what a schematic stores
  SpicePrefix       "C"
  Pins              in SPICE node order
  Parameters        value (required), ic ...      each with a description and what it accepts
  Template          "{name} {nodes} {value}{?ic: ic={ic}}"
  DialectTemplates  { ltspice: "..." }            optional, for simulators with another syntax
  Kind              Element | Ground | Jumper
  ModelParameter    the parameter that names the part's .model
  ModelText         the .subckt or .model the part brings along
  ModelPath         a file the netlist has to load whole
```

- In a template, `{name}`, `{nodes}` and parameters are filled in, `{?x: ...}` is written only when `x` has a value, and
  `{pin_S}` is the node of pin S.
- **Symbols** (`SymbolDefinition`) are vector graphics plus pins with names and positions. They are loaded apart from
  the definition. Melange's own are JSON files ([07](07-file-formats.md)); LTspice `.asy` symbols are read directly (see below).
- **Parameter values** are stored as entered (strings), parsed by `Melange.Core`'s
  engineering-notation parser (`4k7`, `1meg`, `10u`, `{Rload*2}`) for validation
  and display. Expressions in braces are passed through to the simulator.
- What only one simulator knows is a parameter that only that dialect's template uses.
- A parameter has a short `Name` for files, netlists and the MCP server, and a `DisplayName` in words for the Inspector and messages
  (`ic` is *Initial voltage*). Parameters of imported models and blocks have only the name they were given.
- **Parasitics** of the basic resistor (`lser`, `cpar`), capacitor (`rser`, `lser`, `rpar`, `cpar`) and inductor (`rser`, `rpar`, `cpar`)
  have LTspice's names. How they get into a netlist is in [04](04-netlisting.md#parasitics).

## Component library sources

The library is made of **library sources** behind one interface:

```csharp
public interface ILibrarySource
{
    string Id { get; }                               // "melange-basic", "ltspice", "models"
    string DisplayName { get; }                      // the part's badge in the Library pane
    IReadOnlyList<PartInfo>? ImmediateParts { get; } // known without any I/O
    IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync(CancellationToken cancellationToken);
    ComponentDefinition? LoadDefinition(string name);
    SymbolDefinition? LoadSymbol(string name);
}
```

Listing gives only names, descriptions and categories, in batches from a background thread. A part's definition and symbol are
loaded when it is used.

| Source | Content | Shipped with Melange? |
|---|---|---|
| `melange-basic` | A small library drawn by us: resistor, capacitor, inductor, voltage and current source, diode, NPN, PNP, N- and P-channel MOSFET, RF port, ground, the analog function blocks ([04](04-netlisting.md#function-blocks)) , the logic parts ([04](04-netlisting.md#logic-parts)) and an ADC and a DAC ([04](04-netlisting.md#adc-and-dac)) | Yes (same licence as Melange) |
| `ltspice` | Read **in place** from the user's LTspice installation: symbols (`lib/sym/**/*.asy`), standard component databases (`lib/cmp/standard.*`), models and subcircuits (`lib/sub`, vendor `.lib` files) | No, never copied or redistributed |
| `models` | Parts made of the SPICE model files (`.lib`, `.sub`, `.mod`, ...) and folders listed in the settings, read **in place** | No, manufacturers' files keep their own licences |

A project can have its own copies of `models` parts, see [Parts kept in the project](#parts-kept-in-the-project).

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
  `Melange.Formats.LTspice`, shared by the library source, the `.asc` importer and the export.
- `melange-basic` guarantees that Melange works (and its tests run) without LTspice.
  When both libraries offer a part, the UI shows both, with the source as a badge.
- The Library pane lists every part under its category. Basic parts of all sources share
  the categories of `PartCategories` (by SPICE prefix) and start expanded; other parts go by
  the first two folders of their path (`OpAmps`, `Contrib/Wurth`) and start collapsed.
- A schematic stores a reference (`ltspice:res`, `melange-basic:resistor`), never a copy
  of vendor symbol graphics. On a machine without LTspice its parts are drawn as placeholder boxes with pins and are reported.
  LTspice's basic parts (`LTspicePrimitives`) still connect and netlist there; other parts have to be found first.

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
- The files belong to the user, not to the project: on another computer they have to be listed in its settings too, unless the
  project keeps the parts.

**Verilog-A files** (`.va`, `.vams`) and compiled ones (`.osdi`) are imported the same way; each module is a part. Its pins, parameters, units and descriptions come from the
source or the compiled file. A parameter that is a list, and a module with a bus as a pin, are left out and reported. How they run is in
[05](05-simulators.md#verilog-a-models).

### Parts kept in the project

*Keep in project* in the Library pane copies the imported parts on the sheets into the project, so that it opens and simulates
the same on a computer without the model files. The pane offers it while the project uses imported parts that it has no copy of.

- A copy (`ProjectPart`) has the part's definition, its symbol and the SPICE text of its model with the building blocks it
  needs. `PartFile` (in `Melange.Library`) reads and writes it; the file is in [07](07-file-formats.md).
- Sheets refer to the part as before (`models:<file>/<name>`). `BlockCatalog` looks at the project's parts first and at the
  libraries then, so everything that draws, checks or netlists a sheet uses the copy.
- A copy does not follow the model file. *Update from the library* on the part takes it over again, and *Delete from the project*
  goes back to the library's part, after a question. Each is an undo step.
- The Library pane lists the copies under *Project parts*, instead of the same parts of the libraries.
- Copying is up to the user, because manufacturers' files keep their own licences, and whoever gets the project gets the copies.
- A part with a Verilog-A model is copied with its source and the files that includes. One that came compiled (`.osdi`) is not copied: it would only run on the same system.
- Not copied: `melange-basic` parts, which every Melange has; LTspice's, whose library is never copied, so they still need LTspice
  on the other computer; and encrypted models, which only LTspice can read and only from their own file.

### Parts made in Melange

*New part* (File menu, or the plus of the Library pane) opens the part editor, where a part is written as a SPICE `.subckt`, a `.model`
of a diode or transistor, or a Verilog-A module. Saving puts it into the project as a `ProjectPart` called `project:<name>`, in one undo step.

- **The text decides** which pins and parameters the part has. It is read while typing, and the symbol, the pins and the parameters beside
  it follow. With a mistake in the text they stay as they were, and the part can't be saved.
- **The user chooses** the symbol: a box with pins at any of its sides, or an op amp, transistor, diode, source or passive when the number
  of pins fits. They also choose what the symbol calls each pin, the description, and units and descriptions for the parameters of a
  subcircuit, as SPICE has no place for them. Those of a Verilog-A module are in its source.
- `PartDraft.Build` (in `Melange.Application`) makes the part and says what is wrong, with the line. `PartSymbols` draws the same symbols
  for imported parts. The shape is not in the file: `PartSymbols.Read` finds the one that gives the same drawing. A symbol that
  Melange did not draw is kept as it is, until another one is chosen.
- Of a text with several subcircuits, one that no other uses is the part, and those it needs go inside it. A text with a single definition is
  saved as it was typed, with its comments.
- The pencil in the Library pane, and *Edit part* in the Inspector, open the editor again. What is on the sheets uses the changed part at
  once. When the pins moved, the editor says so, because wires do not follow them. Renaming a part renames it on the sheets.
- An imported part (`models:<file>/<name>`) can be edited too. The project gets a changed copy under the same name, as in
  [Parts kept in the project](#parts-kept-in-the-project), and the model file stays as it is.
- *Compile* checks a Verilog-A module with OpenVAF. What the user wrote themselves is trusted when it is saved. A model that
  came with the project is not, also after a change, until they agree to run it ([05](05-simulators.md#verilog-a-models)).

### Code blocks

A code block is a part whose behavior is a C++ or Verilog source of the project, in `library/code/`. A sheet refers to it as `code:<file>`, and `SchematicDocument.Code`
has the sources. ngspice runs it ([04](04-netlisting.md#code-blocks)), after Melange has compiled it ([05](05-simulators.md#code-blocks)).

```cpp
#include "melange.h"

struct Divider : melange::Block
{
    Input clk;
    Output out;
    Parameter by = 2;

    int count = 0;

    void changed() override
    {
        if (clk.rose() && ++count >= by / 2) {
            count = 0;
            out = !out;
        }
    }
};
```

- **The source decides** which pins and parameters the block has: the members of these types, in their order. `CodeBlock.Read` finds them without
  compiling, so a project can be drawn and checked without a compiler. All other members are the state, and each block on a sheet has its own.
- `start()` is called once, `changed()` when an input changes, and `wake()` at the time that `wakeAfter` or `wakeAt` asked for. `melange.h` explains
  everything a block can use. Melange writes it beside the sources for the user's editor, and builds with its own copy.
- **Pins are digital only.** A code block counts as a logic part, and its supply, input threshold, delay and edge time are values of each block. Where a pin meets a voltage,
  these are used to convert. For a voltage as a number, put an [ADC or a DAC](04-netlisting.md#adc-and-dac) in between.
- **The file is the truth.** Any editor can change it. Melange reads the files again before a run and when its window becomes active, so they are not part of undo and do not make the
  project unsaved. A source can include others of the folder.
- **When the pins change**, the blocks on the sheets follow. `CodeBlockChanges` finds the connections that are lost, and the app names them. Wires are not moved.
- *New part* starts one from a template, and *Edit part* opens the source in Melange or in the user's editor. *Compile* shows mistakes with their lines.

**In Verilog** (`.v`, `.sv`) the block is a module:

```verilog
module counter #(parameter WIDTH = 4) (input clk, output reg [WIDTH-1:0] count);
always @(posedge clk) count <= count + 1;
endmodule
```

- **The module** is the one that no other of the file uses, or the one with the file's name. Files of the folder with modules and packages that it uses are found by name, so they
  need no list and no `include`.
- **Pins and parameters** are read by `VerilogSource`, without Verilator. It knows both ways to declare ports, macros and conditions. `VerilogConstants` works out widths from numbers,
  parameters, the operators and `$clog2`, but not from functions of the module. Verilator reads the source again for a run, and a width that it reads otherwise is an error.
- **Parameters are built in**, so each part with other values is built on its own, and a pin is as wide as the part says (`ComponentDefinition.Variant`). A value has to be a number: an expression in
  braces or a sweep is refused.
- **There are only 0 and 1.** Registers start as 0 unless the source sets them, and an input is 1 above its threshold. There is no `x` or `z`, and so no `inout`.
- **A module cannot wait.** A delay or an event inside of a statement is an error, except in `q <= #1 d`, where it is left out as for synthesis. The delay from input to output is a value of the part. `$time` is the
  time of the simulation.
- `$stop`, `$fatal` and failed assertions end the run with their line. After `$finish` the outputs stay as they are.

## Checks

`DesignChecks` runs on every change and fills the Problems pane: no ground, unconnected pins, duplicate designators, missing required
values, parts that are in no library or have no symbol, and problems with blocks. Each `Diagnostic` names the `ObjectId`s it is about, so the
pane can select them. Netlisting repeats the checks that matter to it and refuses a circuit with errors.
