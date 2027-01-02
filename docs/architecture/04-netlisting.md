# 04 Netlist generation

## Pipeline

```mermaid
flowchart LR
    S[Snapshot] --> C[Connectivity]
    C --> EL[Elaboration and checks]
    L[Library] --> EL
    P[Simulation profile] --> EL
    EL --> IR[Netlist IR]
    IR --> V[Dialect validation]
    V --> W[Dialect writer]
    W --> T[Netlist text]
    W --> SM[Source map]
    EL & V --> D[Diagnostics]
```

1. **Connectivity** gives nets per sheet ([03](03-schematic-model.md)).
2. **Elaboration** (`Elaborator`) resolves each instance to its definition, gives elements and nodes legal unique names, turns sheets used
   as blocks into subcircuits and checks what would make the netlist useless, such as a missing ground.
3. The result is a **simulator-neutral IR**.
4. **Dialect validation** reports what the simulator cannot do, such as an analysis it does not have or a sweep of a source that
   does not exist.
5. A **dialect writer** prints the IR as text for one simulator, with the models the parts bring along, and records the lines in the
   **source map**.

All steps are pure functions of their inputs and are covered by golden-file tests.

## Netlist IR

```text
NetlistDocument
  Title
  Profile         the simulation profile: analysis, sweeps, saves, measurements, options
  Elements        [ NetlistElement(name, designator, definition, nodes, properties, origin) ]
  Subcircuits     [ NetlistSubcircuit(name, sheet, ports, parameters, elements, couplings, directives) ]
  GlobalNodes     nets that are the same inside every block
  Couplings       [ NetlistCoupling(name, inductors, coefficient, origin) ]     one K line in LTspice, one for every two inductors in ngspice
  RawDirectives   [ RawDirective(text, origin) ]     models, parameters, and directives as written
  Tolerance       part values per tolerance run
  SourceMap
```

`origin` is the `ObjectId` of the object, and of its sheet, that a statement comes from. An element keeps its definition
and values instead of text, so each dialect prints it with its own template. Parameters and models are no objects on a sheet;
their ids are made from their names.

### Sheets used as blocks

- One `.subckt <name> <nodes> params: <defaults>` per sheet, after the top-level elements,
  and an `X` line per block with only the values given on that block.
- A port that is a bus is a node for each of its nets, in their order.
- Directives that concern the whole simulation (`.options`, `.save`, `.meas`, analyses, ...) are
  written at the top level, because LTspice rejects them inside a `.subckt`. Others
  (`.model`, `.param`, `.ic`, ...) stay in the block. The project's models are at the top level, where every block sees them.
- Nets with a global label are listed in `.global`.
- A `.subckt` line cannot join two of its nodes, or join one to ground or a global net. When a
  sheet does that, the netlister asks for the same connection outside the block.
- LTspice saves nothing inside a subcircuit by default, and its wildcards stop at a `:`. Unless the
  profile or a directive chooses what to save, the LTspice dialect writes one `.save` line for the top level and one
  per block, so that everything inside can be probed.

### Net names

A net keeps its name when the simulator takes it (`INetlistDialect.IsNodeName`); what it does not take becomes `_`. LTspice takes the
net of a bus, `D[3]`. ngspice reads brackets as the lists of its digital devices, so there it is `D_3_`. The source map has the
schematic's name for both, and results show that.

## Analysis model (`Melange.Analysis`)

A **simulation profile** is a named, saved configuration: one primary analysis plus
options, sweeps, saves and measurements. A project can hold several profiles
("Startup transient", "Loop gain AC"); the user picks one when running.

Analyses are typed records with units, not strings:
`Tran(stop: 1ms, step?: 1us, start?: 0, maxStep?, uic: bool, startup: bool)`,
`Ac(sweep: Dec(points: 100), start: 1Hz, stop: 10MHz)`,
`Noise(output: V(out), source: V1, sweep, points, start, stop)`, `TransferFunction(output: V(out), source: V1)`, `SParameters(sweep, points, start, stop, noise: bool)`, and so on. The frequencies of `Ac` and `Noise` can also
be a list. A DC sweep has one source: the outer sources of a nested one are sweeps of the profile, which is the same
circuit run in the same order (LTspice gives identical results). The UI binds forms
to these records; the writers print them per dialect. Users who need something
exotic use a raw directive on the sheet.

The output of a `TransferFunction` is a voltage, `V(out)` or `V(a,b)`, or the current of a voltage source, `I(V2)`: both
simulators take nothing else. It has no signals, so no `.save` lines and no ammeters are written for it.

`SParameters` needs ports: the part `melange-basic:rfport`, a source with a number and an impedance. `RfPorts` checks them before a
run and names the part: the numbers have to be 1, 2, and so on, without a gap or a repeat, the impedances numbers above 0, and no
port can be inside a block. The noise figure needs exactly two. A new port gets the first free number. In the other analyses a port
is a source with its impedance in series, so the same circuit also has a transient and an operating point.

### Tolerance runs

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

### Parasitics

Resistors, capacitors and inductors can have a series resistance and inductance and a parallel resistance and capacitance (`Parasitics`).
Those in series are inside, those in parallel are across the whole part.

- **LTspice** has them for capacitors and inductors, on the part's own line (`C1 out 0 1u Rser=10m Lser=1n`). It has none for resistors, so
  those become parts of their own, `Lmelange_lser_R1` and `Cmelange_cpar_R1`. An `.asc` export leaves those out and says so.
- **ngspice** has none, so all of them become parts of their own. Its parasitic resistances make no noise, as LTspice's.
- The part keeps its name, and an inductor its first node, so a coupling (`K1 L1 L2 0.9`) is between the inductances.
- `I(C1)` and `I(L1)` in ngspice are the whole current into the part. `I(R1)` is the current through the resistance, without that of `cpar`.
- Nodes and parts that Melange adds are not in the results. Tolerances only move the part's value.
- An empty field or a 0 is none. Only LTspice's inductors differ: they have 1 mΩ in series unless `rser` is given.

### Function blocks

The parts of `FunctionBlockParts` (gain, sum, multiplier, divider, limiter, integrator, differentiator, transfer function, table, hysteresis,
slew rate) have no template. `FunctionBlocks` writes them for each simulator. A signal is the voltage of a net against ground.

- **ngspice** gets its own code models (XSPICE), an `A` line and a `.model` for each block.
- **LTspice** gets sources that do the same: linear blocks as `E` and `G` sources, others as a `B` source with a formula. Hysteresis, slew rate
  and an integrator with limits have no such formula, so in LTspice they are errors in the problems list that say to choose ngspice.
- **Transfer functions** are integrators made of controlled sources and capacitors, in both. ngspice's `s_xfer` starts from rest, which
  gives a wrong operating point and DC sweep, and LTspice's `Laplace` is inexact in a transient. The degree of the numerator cannot be above
  that of the denominator.
- **Noise:** blocks make none. LTspice leaves out the noise of a resistor whose node leads only to `B` sources, so it gets a resistor of
  1 TΩ without noise next to them.
- Values that do not go together, such as a table with more inputs than outputs, are errors in the problems list. Values in braces are only
  known to the simulator.
- What Melange adds for a block is named `melange_fb...` and is not in the results.
- **No block reads a file**, as ngspice's `filesource` does. A project would then depend on a file that is not part of it. A `PWL` source has
  points from the project itself.

### Logic parts

The parts of `LogicParts` (inverter, buffer, AND, OR, NAND, NOR, XOR, Schmitt trigger, D and SR flip-flop) have no template either.
`LogicElements` writes them. They have no supply pins: the supply voltage, input threshold, delay and edge time are values.

- **LTspice** gets its A-devices, which work with voltages.
- **ngspice** gets its event-driven models. There a net is either digital or a voltage, and nobody draws which: `LogicNets` works it out.
  - A net with pins of logic parts only is digital. Where anything else is on it, it is a voltage, and each logic pin gets a converter
    with the threshold or the levels of its part. Ground and global nets are voltages, and so is the input of a Schmitt trigger.
  - A net through the port of a block is digital only when it is in every use of the block, because the block is written once.
  - A net is also a voltage when the high level of its driver is below the threshold of an input, or when the driver's supply is a
    parameter of a block that the net leaves.
  - A net is also a voltage when the supply of a driver is an expression, such as `{VDD}`, as Melange does not know its high level then.
  - The digital net `clk` is written as `melange_d_clk`. In the results it is the digital signal `D(clk)`, not a voltage
    ([06](06-results.md#digital-signals)). A comment in the netlist names it, with the voltage of its high level.
- **The same times in both:** the delay is from the input at its threshold to the output halfway, so it cannot be shorter than half an edge.
  A pulse shorter than the delay does not get through a gate. ngspice notices a voltage at the threshold at the end of a time step, so the
  delay from a voltage can be up to one step longer.
- **A fault in ngspice:** a pulse a little shorter than the delay can get through, and then the output stays wrong until the next change of the
  input. It happens when the pulse comes from an edge of a voltage and ngspice repeats a time step just then (seen with 42 and 47). A smaller maximum
  time step makes it rare.
- **Flip-flops** start low. Preset and clear together change nothing, and the reset of an SR flip-flop wins, as in LTspice. ngspice's models
  have an unknown output there, so Melange puts gates in front of them.
- **Unused pins:** preset, clear and the outputs need no wire. An input that nothing drives is low, and reported.
- **Loops without a rest state**, such as a ring of inverters, do not start in ngspice, and the message says what helps: an `.ic` on the
  capacitor of the loop, or a gate that holds it.
- Two outputs on one net are an error in ngspice.
- What Melange adds for a part is named `melange_lg...` and is not in the results.

### ADC and DAC

`ConverterParts` has the two parts between a voltage and a number on a bus. They count as logic parts: the bits are pins of logic, and the
voltage is a voltage.

- **The number of bits is a value of the part**, 2 to 24, and the pin `D[7:0]` is as wide as it says. So the definition depends on the part's values:
  `ComponentDefinition.Variant`, which `ComponentDefinition.For` asks. Whoever needs the pins of a part has to go through `For`. An expression is not possible here.
- **The range** goes from the lowest voltage to the highest. With n bits it has 2ⁿ steps, and the highest number starts one step below the end. Outside, the ADC
  gives the lowest or highest number. The ADC rounds down, so a voltage comes back from a DAC up to one step lower.
- **The ADC has no clock.** Its number follows the voltage, as far as the time steps go. Something that samples takes the number when it wants to.
- **The settling time** of the DAC is for the whole range, and a smaller change takes a part of it.
- **ngspice** has them since version 47, as `adc_bridge` and `dac_bridge` with several bits. An older one would take the highest bit and say nothing, so
  `NgspiceVersions.Refusal` stops the run.
- **LTspice** cannot run them, and the message says so. The `.asc` export leaves them out.

### Code blocks

A [code block](03-schematic-model.md#code-blocks) is written for ngspice as its model `d_cosim`, which loads a library and calls it when an input changes
(`CodeBlockUses`):

```text
.model melange_code_A2 d_cosim(simulation="./melange_code_1.so" delay=7.5E-09 irreversible=1 sim_args=["{kp}"])
```

- **Each block has its own copy of the library**, as a system loads the same file only once, and two blocks would share what is `static` in the source. The name ends in `.so` on
  Windows too.
- **`irreversible`** is a different number for each block, as ngspice calls them in this order and allows none twice. Inside a sheet that is used as a block it is a
  parameter of the `.subckt`.
- **Steps back:** ngspice can repeat a time step that a block has already run. The wrapper keeps the last states of a block and goes back to the one of that time. This needs a block that
  can be copied; one with a `std::unique_ptr`, for example, only goes on.
- **Parameters** that are numbers are in a file beside the library (`melange_code_1.so.txt`). Expressions go through `sim_args`, so that a sweep can change them. ngspice
  has that since version 44, and a run with an older one is refused. Those of a block in Verilog are built into the library.
- **LTspice** cannot run them, and the message says so. The `.asc` export leaves them out.

## Dialects

Each simulator package provides an `INetlistDialect`; there are `LTspiceDialect` and `NgspiceDialect`:

```csharp
public interface INetlistDialect
{
    string Id { get; }                                   // "ltspice"
    bool IsNodeName(string name);                        // may this net name stay as it is?
    IEnumerable<Diagnostic> Validate(NetlistDocument document);
    NetlistArtifact Write(NetlistDocument document, NetlistWriteOptions? options = null);
    IReadOnlyList<string> ProfileLines(NetlistDocument document);   // the profile as directives, for exports
}

public sealed record NetlistArtifact(
    string Text, string FileExtension, SourceMap SourceMap, IReadOnlyList<Diagnostic> Diagnostics);
```

`NetlistArtifact.VerilogA` lists the parts whose models have to be compiled before the run.

What a dialect cannot express is an error or a warning. It is never dropped silently.

The LTspice dialect writes `.step` for sweeps, `.meas` for measurements and, unless the profile allows compressed waveforms,
`.options plotwinsize=0`, because LTspice compresses them lossily by default.
It refuses a `.step` with one value, so such a sweep sets the parameter, source or temperature instead (`OneValueSweeps`).

Simulators differ in more than syntax, which is why sweeps and measurements are data in the profile and not text. The ngspice dialect:

- **Sweeps and tolerance runs** repeat the run, because ngspice has no `.step`. The netlist is the one of the first step, and comments
  give the values of the others (`NgspiceSteps`), so the file still says all that was run. Of nested sweeps the first changes fastest, as in LTspice. The parts of a tolerance run get the same
  values as in LTspice.
- **Parts with a Verilog-A model** are devices with the letter `N` and a `.model` of their own ([05](05-simulators.md#verilog-a-models)).
- **Tables** (`table()`) in `.param` lines are written out as sums of ramps.
- **Measurements** are written as comments. `NgspiceMeasurements` works them out from the results, since ngspice's own `.meas` differs
  from LTspice's.
- **Currents** are read with a 0 V source in series with a part where ngspice cannot save them. These sources stay hidden.
  With `uic`, a net's voltage from `.ic` goes to the nodes behind them too.
- **Sources** get a rewritten waveform where the two differ, such as relative times in a PWL list.
- **Text from users** may not start other programs: `.control` blocks, `*#` lines and the models `d_process` and `d_cosim` are refused,
  also in model files that the netlist includes.

## Name sanitization

Designators and net names become legal SPICE identifiers: other characters than ASCII letters, digits and `_` are replaced by `_`, and
names that would clash get a number. A net name the simulator takes as it is stays unchanged (LTspice takes `+V` and `$G_VDD`), so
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
