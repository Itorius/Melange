# 06 Results and waveform viewing

## Dataset model

```text
Dataset                         one result file
  Plots[]
    Name, AnalysisKind          transient, AC, DC, operating point, noise, ...
    Scale : ResultVector        time / frequency / sweep variable; none for an operating point
    Vectors[] : ResultVector    V(out), I(R1), ...
    Digital[] : DigitalSignal   D(clk), ...: for each step, the times at which it changed and its states
    Steps[]                     for stepped runs: index range + parameter values
    IsComplex                   AC results
  Measurements[]                the values of .meas
ResultVector
  Name, Kind, Unit
  Storage : IVectorStorage      real or complex values
```

- Vectors are **lazy**: opening a large raw file reads its header, and for stepped runs its scale. `IVectorStorage`
  copies out the range of values that is asked for.
- Binary raw files are **memory-mapped** and read in place, also when the values of one point are next to each other
  (the normal layout). Text files are parsed when they are opened.
- LTspice stores transient values as float32, and they are read from the file as they are.
- The dataset does not know the schematic. The run's source map gives the vectors the user's names ([04](04-netlisting.md#source-map)).

## Raw-file readers

`LTspiceRawReader` reads the raw files of LTspice:

- The header is UTF-16LE in current versions and 8-bit text in older ones.
- A transient run has float64 for the time and float32 for the rest, unless the `double` flag is set. AC results are complex float64.
- The `fastaccess` flag means that the values of each vector are next to each other.
- Time values may carry the sign bit as a marker, so the absolute value is used.
- Steps are found where the scale starts again, and get their `.step` values from the log (`LTspiceLogReader`).

`NgspiceRawReader` reads those of ngspice, binary and text:

- One file can hold several plots, such as the spectrum and the totals of a noise analysis.
- All values are float64, and the text is 8 bit.
- Vectors get the names LTspice gives them (`V(out)`, `I(R1)`), so expressions and cross-probing work the same. What Melange added to
  the netlist for its own use, and ngspice's internal nodes, are left out.
- The steps of a run are plots after each other, whose titles end in `(step 2 of 5)`. They become one stepped plot. A step that failed
  is there without points, so the others keep their numbers.
- The point count is missing when a run was stopped. Then the complete rows are counted.

The formats are only loosely documented and change between versions. So the tests read small files that the simulators
wrote (`tests/fixtures/ltspice`, `tests/fixtures/ngspice`) and check the values.

`ISimulatorBackend.CanReadResults` looks at the start of a file, so raw files can also be opened or dropped on the window without a
project.

## Digital signals

Digital nets ([04](04-netlisting.md#logic-parts)) have signals of their own, `D(clk)`. They are 0, 1, unknown or high impedance, and have their own
times: each run has a `LogicWave` with the state at the start and every change after it.

- `VcdReader` reads the VCD files that ngspice writes next to its raw file (`netlist.vcd`), and `NgspiceDigital` adds the signals to the plot. That of a
  run with steps has those of all its steps, each after a comment with its number.
- `Plot.Find("D(clk)")` gives the signal as an ordinary vector with a value of 0 or 1 at each point of the plot, so expressions, traces and tables take it. An unknown
  state and high impedance are no value: a gap in a trace, `x` and `z` in tables and files.
- `V(clk)` gives the same signal as a voltage, with the high level of the part that drives the net, so circuits and profiles made for LTspice still
  work. It is not in the list of vectors.
- **Exact times:** measurements, statistics and the CSV file use the changes themselves and not the points of the plot (`DigitalCurve`).
- In expressions `D(clk)` is the signal when there is a digital net `clk`, and a derivative otherwise: `D(V(out))`.
- LTspice has no digital nets. A layout or a saved signal with `D(clk)` means `V(clk)` there, and the other way round.
- **During a run** the signals are in the list but have no states. ngspice writes them when the run is over.

### Lanes

The plot draws digital signals on a line each (`PlotLane`) below the traces, with the same x axis and cursors.

- An unknown state is hatched in red, and high impedance is a dashed line at half the height. Both can be told apart without the colours.
- **A voltage as a digital signal:** `logic(V(out), 2.5)` is high from 2.5 V on. Its changes are where the line between two points crosses the threshold. This
  works with every simulator; of a net that is digital already it takes the signal itself.
- **Buses:** `hex(D(q1), D(q0))`, `dec(...)` and `bin(...)` read signals as a number, the most significant one first. In hexadecimal and binary only the digits that are not
  known are `x` or `z`; in decimal the whole number is. Inside them the name of a bus stands for its nets: `hex(D(D[7:0]))`, `hex(logic(V(D[7:0]), 2.5))`.
- **Probing a bus** plots it that way, with one threshold for all its nets, halfway between the lowest and the highest value. It takes a finished transient or DC sweep.
- These are expressions, so they are saved with the layout, can have a name, can be used in others and follow when a net is renamed. The menu of a vector makes them
  (*Show as logic*, *Show signals as a bus*) and changes the format. The threshold it starts with is halfway between the lowest and the highest value.
- **Cursors** read every lane together with the picked trace. Moved over a lane, they are pulled to its changes.
- **Speed:** `LaneDrawing` walks over the changes in view while they are wider than a pixel. Where they are not, it searches for the next one pixel by pixel and draws a
  filled block. So a frame costs at most one search for each pixel of a lane, however many changes there are. Eight signals with a million changes each and their bus take
  about 4 ms (`lanes` in the [benchmarks](../../benchmarks/README.md)).
- Lanes are read once, when they are shown; a voltage is read to its end for this, on another thread. During a run they stay empty until it ends.
- Steps have a lane each, a tolerance analysis one for the nominal run and one for the picked run, and a compared run its own.

## Live data

`LTspiceLiveReader` follows the raw file while LTspice writes it:

- The file is opened briefly for each look, shared for reading, writing and deleting, so LTspice can
  rewrite it. New complete rows are copied into growing columns in memory. The header's point count is
  ignored, because it is only filled in at the end; trailing rows of zeros are held back.
- With waveform compression on, LTspice writes the newest points in full and later writes the fewer
  points it keeps over them, up to 1024 at a time (seen with 26.2.1). So the end of the file is read
  again on every look. `Plot.SettledCount` says how many points are final; the ones after it are true
  samples too, but the next plot may have others in their place, or fewer.
- Every look gives an immutable `Plot`. `PlotViewModel.Grow` swaps it in and keeps traces,
  expressions, zoom and cursors. Min/max pyramids continue from the previous ones.
- `NgspiceLiveReader` does the same for ngspice, which never changes a row it wrote: every complete row is
  settled. The rows end where the header's point count says once that is filled in, because another plot
  can follow. `NgspiceLiveSteps` makes one plot of the steps of a run, several of which are simulated at
  the same time; only the points up to the first unfinished step are settled.
- `LiveFollower` (Melange.Simulation) looks for new results and reports them, for both simulators. How often is a
  setting (250 ms unless changed).
- The x axis covers the whole expected run from the start (`RunExtent`), so the curve fills it.
- Spectrum and measurements wait for the end. More than 20 steps are redrawn at most once a second.
- When the run ends, the final raw file replaces the live plot and takes over its state.
- Following stops at 512 MB of results (a setting) or when the memory is full, with a line in the log;
  the run itself goes on.
- A cancelled or failed run keeps what it wrote, marked "Unfinished". The raw reader opens such files
  by counting rows when the header has no point count.
- Settings > "Plot results while a simulation runs" turns it off. The CLI does not follow runs.

That LTspice writes the file continuously is taken from its padded headers and third-party
documentation. The integration test `Results_can_be_followed_while_LTspice_works` checks it against an
installed LTspice, and `Results_can_be_followed_while_ngspice_works` an installed ngspice (seen with 42 and 47).

## Decimation for plotting

Drawing millions of points per trace per frame is not feasible, and drawing every
Nth point hides spikes. Approach:

- **Min/max per pixel column**: for the visible X range, each pixel column gets
  the min and max of the samples falling into it, drawn as a vertical span plus
  connecting lines. Visually exact, O(visible samples).
- **Min/max pyramid** (`MinMaxPyramid`, built in the background, per vector): min and max for blocks of 32 samples, and for pairs of
  blocks above that. Any zoom level is served in O(pixels * log) instead of O(samples).
- Non-uniform time steps (adaptive SPICE timestep) are handled by binary search on
  the scale vector to find the sample range of each pixel column.
- When zoomed in far enough that samples are sparse, draw the real points (optionally with markers).

The decimation engine lives in `Melange.Results` (UI-free, unit-tested); the
`WaveformPlot` control only rasterises its output.

## Rendering and GPU acceleration

- `WaveformPlot` draws directly on Avalonia's Skia canvas in a custom draw operation.
  Avalonia renders Skia on the GPU (Direct3D, Metal, Vulkan or OpenGL depending on
  platform), so the plot is GPU-accelerated without custom shader code.
- Speed comes from doing little work per frame. After min/max decimation a trace
  is at most about two line segments per pixel column, a few thousand per trace
  whatever the sample count. Each trace is drawn as one `SKPath`, rebuilt per frame
  from the decimated points (decimating 10M points takes about 1-2 ms per trace).
  Dense, decimated traces are drawn without antialiasing: they are mostly vertical
  min/max spans, and antialiasing made them several times slower to rasterise.
- There is no OpenGL or shader code of our own. Drawing goes through the small `ITraceRenderer` interface, which also serves the
  pictures for export and for agents ([10](10-automation-mcp.md)).

## Expressions and measurements

- **Trace expressions** (`Melange.Results.Expressions`): `V(out)-V(in)`, `V(a,b)`,
  `V(out)/I(R1)`, `db(V(out))`, `ph(...)`, `d(...)` (derivative over the x axis), `integ(...)`
  (running integral), `logic(...)`, `hex(...)`, `dec(...)` and `bin(...)` for [lanes](#lanes), `abs`, `sqrt`, arithmetic with `^`, values such as `4k7`. As in LTspice,
  `log` is the natural logarithm and `log10` the decimal one. A small parser produces a tree
  that evaluates any range of points when it is read, so an expression is a `ResultVector` like
  any other: opening stays lazy and decimation, cursors and steps work unchanged. AC results stay
  complex until a function such as `mag` or `db` makes them real; units follow the operands
  (`V*A` is W) where they are clear.
- **Named expressions** (`ExpressionNames`): `gain = V(out)/V(in)` gives an expression a name, which the plot, the legend
  and the cursors show and other expressions can use. Names belong to the project (`Project.Expressions`), so every
  profile has them; unnamed expressions are part of a profile's layout. Renaming one renames it in the expressions that
  use it. A name cannot be that of a function or a constant, or depend on itself. For a result file opened on its own,
  names last until it is closed.
- **Cursors**: two cursors per plot pane, with readouts of value, delta, slope and 1/dt.
- **Frequency response** (`Melange.Results.Measurements.FrequencyResponse`): with
  the cursors on an AC trace, the readout also lists -3 dB bandwidth, unity-gain frequency, phase
  margin and gain margin, a row per step. The bandwidth is relative to the low-frequency gain
  when the gain is flat there, to the high-frequency gain for a high-pass, else to the peak. The
  margins compare the phase at the lowest frequency with what the gain's slope there implies, so
  loops with integrators and loop gains measured inverted come out right; the panel says when it
  turned the phase. A number that does not exist in the sweep is a dash.
- **Statistics over a range** (`SignalStatistics`): minimum, maximum, average and RMS, for agents (`get_vector_stats`). In the app the
  same comes from measurements of the profile.
- **Spectrum** (`Melange.Results.Spectra`): a button in the plot toolbar (F) switches a
  transient result to the spectra of its traces, a `Plot` like any other whose vectors are worked out
  when first read. Levels are in dB relative to 1 V or 1 A RMS, as in LTspice. The uneven time steps
  are first put on an even grid along a curve through the points (modified Akima), because joining
  them with straight lines adds distortion of its own; then a small built-in transform is used, so
  there is no extra dependency. Windows: Hann, flat top, Blackman-Harris, none. Expressions are worked
  out on the waveforms and then transformed.
- **Distortion**: under a spectrum, the fundamental, harmonics 2 to 10 and the THD of a trace, per step.
  It is measured apart from the drawn spectrum, over the last whole periods of the chosen time range,
  so that every harmonic falls on a point of the transform. The fundamental is the strongest frequency,
  found from how its phase moves between the two halves of the range, or typed in.
- **Noise** (`Melange.Results.Measurements.NoiseSummary`): a noise analysis gives densities in V/√Hz: the
  output (`V(onoise)`), the same referred to the input (`V(inoise)`), and what each part adds (`V(R1)` is the noise of
  R1, not a net's voltage). Under the plot are the totals over the simulated band and the parts with the largest shares of the
  noise power. Between points the density is a straight line on a log-log plot, so white and 1/f noise add up
  exactly. A semiconductor also has its noise by source (`V(Q1.rb)`), which can be plotted but does not count beside the
  part's total. `sqrt(integ(V(onoise)^2))` plots the running total. Probing a part plots its noise.
- **Transfer function:** the two simulators name its three results differently (`V1#input_impedance`, `v(v1#Input_impedance)`).
  The readers call them `gain`, `Rin` and `Rout` (`TransferFunctionVectors`). The gain's unit follows from what the output and the
  source are. Without steps they are a short table; with steps the table under the plot has a row per step, and the gain is
  plotted. ngspice writes an infinite resistance as 1e20, which is shown as "infinite".
- **S-parameters:** ngspice's `v(S_2_1)` is called `S21` (`SParameterVectors`; `S10_1` with a port above 9), also in expressions, and
  the same goes for `Y21` and `Z21`. A new run plots `S11` and `S21` in dB and degrees. With noise there is a second plot, "Noise
  figure": `NF` for the impedance of port 1 and the lowest possible, `NFmin`, in dB, and `Rn` in Ω; `Sopt` is the reflection that
  gives `NFmin`. The noise figure refers to the circuit's temperature (27 °C unless the profile sets it), not to the 290 K of the
  IEEE. ngspice has no noise figure for a circuit without noise. Measurements and goals of the
  optimizer take the names too: `S21` is then in dB, as an AC value is, and a crossing of it is at a magnitude; `dB(S21)` crosses at
  a level in dB.
- **Smith chart:** S-parameters have one where AC results have a Nyquist plot, with the same curves and cursors (`NyquistPlot.Smith`,
  `SmithGrid`). The grid is the impedance as a multiple of the port's. A cursor on a reflection, such as `S11`, also shows the
  impedance in Ω, from the impedance of that port, and the standing wave ratio. `Y` and `Z` parameters are not drawn on it.
- **Touchstone** (`Touchstone.Write`): S-parameters as `.s1p`, `.s2p` and so on, version 1, real and imaginary parts, in Hz, with the
  noise parameters of two ports of equal impedance. The format has one impedance for all ports, so a circuit with different ones is
  converted to that of port 1, with a comment in the file. A sweep gives a file for each selected step.
- **`.meas` results** reported by the simulator are parsed from its log and shown in
  a table beside the plot, or under it in a narrow window: a row per measurement and
  step, steps labelled with their `.step` values. `Dataset.Measurements` carries them
  (`MeasuredValue`: the value, where it was taken, and for AC values dB and phase, as
  LTspice prints `(-3.01dB,-45°)`).

## Results view

- **An axis per unit:** the first unit plotted has the left axis and the second the right one. A third gets a plot of its
  own below, with the same x axis (`PlotAxis.Below`); more units share it, without a unit on its axis. AC plots keep
  magnitude and phase.
- AC plots: magnitude in dB over phase in two panes that share the log frequency
  axis, pan, zoom and cursors; a toggle in the plot toolbar puts both on one pane with two Y
  axes, and the choice is saved with the layout. Phase is continuous: it runs through ±180°
  instead of jumping, and starts again at each step.
- **Nyquist plots** (`NyquistPlot`): a button in the plot toolbar (N) draws the same AC traces in the complex plane, with an arrow
  towards higher frequencies and the negative ones faint. Both axes have one scale. The circle of gain 1 is dashed and the
  critical point marked: -1, or +1 for a loop gain that `FrequencyResponse` finds measured inverted. A second button zooms to that point,
  which a large low-frequency gain otherwise hides. The control takes the `PlotTrace`s of `WaveformPlot` and leaves out real ones; it does not
  decimate, but skips points within a fraction of a pixel and cuts lines at the edge of the view. The cursors are those of
  the Bode plot and are dragged along the curve. Tolerance runs are thin lines, because a band over the
  frequency has no counterpart here. The CSV has real and imaginary parts. The choice is saved with the layout.
- Stepped results: one colour per step, a step selector, legend with parameter values.
- **Cross-probing**: Alt+click in the select tool, or any click with the
  probe tool (B; P is ground), on a wire, label or port plots `V(net)`, or the lane of a digital net; on a part, its
  current (`I(R1)`, or a subcircuit's first pin current `Ix(X1:...)`). Logic parts have none. Pointing at a
  trace, its legend entry or its vector lights its net (or part) on the schematic. The
  run's source map links the two, and vectors are shown in the user's names (`I(load)`
  for the netlist's `I(Rload)`), also in the saved layout. When a net or part is renamed, the results that are open are shown under
  the new name, and so are the expressions, so nothing has to run again. Runs from before keep the names they ran with.
- **Comparing runs**: a list above the plot draws another run of the profile over the shown one, dashed in
  the same colours; "The run before" stays with the run before after every new run. The Project pane compares with
  any run kept in the project that did the same kind of analysis. Traces and expressions are matched by the simulator's names, so
  a net without a label may have another number in an older run; what the other run does not have is named. A line
  says which parts changed in between, and measurements are listed side by side with their change. The other run is
  read from its own raw file, which is closed when the comparison ends or the run is deleted.
  Several runs selected in the Project pane are drawn together: each has a colour of its own, since the shown run's colours
  would not tell them apart, and the measurements get a column per run.
- **Tolerance runs**: for Monte Carlo and worst case the plot draws the nominal run as a line and, behind it,
  a band from the lowest to the highest value of all runs, or every run as a thin line (a toggle in the toolbar). The
  band is worked out per pixel column from the decimated runs (`Envelope`), and again only when the x axis or the
  width changes. One run can be picked: its curve is drawn too, and the values its parts had are listed. The runs
  left unchecked in the list of runs (for an opened file) do not count for the band. Measurements are summed up in a row each: nominal, lowest and highest
  (and in which run), mean, sigma, and in how many runs it failed. Distortion, noise and stability margins are listed
  for the nominal and the picked run. The part values come from the netlist of the run, so results of an earlier
  session or opened from a file show the spread without them.
- The steps of a stepped operating point are one value each and are drawn as one curve over the stepped parameter.
- Plot layouts (which traces, panes, axis ranges) are saved per simulation profile
  so re-running a simulation refreshes the same view.
- Export: plots as PNG, SVG or PDF ([07](07-file-formats.md#schematics-and-plots-as-pictures)), and their data as CSV
  (`CsvExport`): every sample of the plotted traces, not only those in view, and a row for each change of a digital signal or a bus. AC results are in dB and degrees. The runs of a
  sweep are below each other with the swept values in columns of their own. Numbers have a decimal point in every
  locale. A run it is compared with is not included.
