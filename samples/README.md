# Examples

Projects to open in Melange (*File > Open example*, or from the start page) and run. Melange opens a copy, in `Melange Examples` in your
documents; to work on the files here, use *File > Open* on the `.mproj` file. Each has a note on its sheet, several
simulation profiles, and the plots already chosen, so a run shows something at once. Pick a profile next to the run
button and press F5.

They run in LTspice and in ngspice, except `rf-filter` and `thermostat`, whose S-parameters, hysteresis and slew rate need ngspice, `adc-dac`, whose converters need ngspice 47 or later, `digital-buck`, which needs that and a C++ compiler, `sar-adc`, which needs ngspice, Verilator and a C++ compiler, and `tunnel-diode`,
whose model needs ngspice and OpenVAF. Only `current-sink` needs LTspice to be installed, also to run in ngspice, because it uses parts from its library; the
others use Melange's own parts.

| Example | The circuit | What it shows |
|---|---|---|
| [rc-lowpass](rc-lowpass) | RC low-pass | The smallest project: a transient and an AC profile, and the optimizer set up for a cutoff of 10 kHz |
| [transistor-curves](transistor-curves) | A transistor and a diode | Operating point, DC sweep, temperature sweep, a source stepped through a list, trace expressions (`Ic(Q1)/Ib(Q1)`), the small-signal resistance of a diode |
| [rlc-resonance](rlc-resonance) | Series RLC | Parameter sweeps: list, by decade, by octave, and two at once; peak and rise time measured for each value |
| [real-passives](real-passives) | Capacitors, an inductor and a resistor | Parasitics: series resistance and inductance, parallel resistance and capacitance; impedances as named expressions |
| [audio-amplifier](audio-amplifier) | Common-emitter stage | Spectrum and THD, noise by part, random and worst-case tolerances, tolerances of single parts, a named expression (`gain`) |
| [butterworth-filter](butterworth-filter) | 4th-order low-pass | Blocks in blocks, block parameters, global labels, tolerances inside blocks |
| [opamp-stability](opamp-stability) | CMOS op-amp | Loop gain with phase and gain margin, against the compensation capacitor, next to the step response; a Nyquist plot; the optimizer set up for a phase margin of 60° |
| [rf-filter](rf-filter) | 100 MHz low-pass between 50 Ω ports | S-parameters with RF ports: what passes (`S21`) and what is reflected (`S11`), against the inductor; a Smith chart; cutoff and mismatch measured; the optimizer set up to move the cutoff to 150 MHz; *File > Export* writes a Touchstone file. Needs ngspice |
| [control-loop](control-loop) | Speed control of a motor | Function blocks: a PID controller, a limiter and the transfer functions of a motor and its sensor; the step response with a load, next to the loop gain with its margins, against the gain of the loop |
| [thermostat](thermostat) | An oven with a thermostat | Function blocks for what is not linear: hysteresis, a slew rate, a table, a product and a quotient. Needs ngspice |
| [gate-driver](gate-driver) | A driver for a half bridge | Logic parts: a latch that starts and stops, an oscillator with a Schmitt trigger, a divider, and dead time from an RC delay; dead time and frequency measured against a resistor; digital signals as lanes below the voltages |
| [decade-counter](decade-counter) | A counter from 0 to 9 and its staircase | Buses: a wire with four nets, bus taps, and ports that take a whole bus into a block; the bus as a number in a lane below the voltage |
| [adc-dac](adc-dac) | A sine through an ADC and a DAC | Converters between a voltage and a number on a bus, with 4 bits: the staircase, the number in a lane, and what happens outside the range, over time and in a sweep of the voltage. Needs ngspice 47 or later |
| [buck-converter](buck-converter) | 12 V to 5 V at 500 kHz | Live plot of a long run, saved signals, simulator options, compression, start from initial conditions, power as an expression, a capacitor with its own series resistance and inductance, a load step drawn with points (`PWL`) |
| [digital-buck](digital-buck) | 12 V to 5 V, regulated by a program | A code block: the controller is written in C++, with a PID regulator, a soft start and a pause between the two transistors. It reads the output through an ADC. A load step, and a sweep of one of its parameters. Needs ngspice 47 or later and a C++ compiler |
| [sar-adc](sar-adc) | An 8-bit ADC made of parts | Code blocks in Verilog: a clock divider, and the control logic that finds the number bit by bit. Around them are a sampling switch, a comparator and an R-2R ladder as the DAC. A sine, one conversion from close up, and a DAC that is too slow for the clock. Needs ngspice, Verilator and a C++ compiler |
| [flyback-converter](flyback-converter) | 12 V to 5 V at 100 kHz | Coupled inductors as a transformer, the coupling as a swept parameter, the voltage spike of the leakage inductance |
| [ring-oscillator](ring-oscillator) | Five CMOS inverters | One block used five times, an `.ic` directive, a period measured from the 5th to the 15th edge, a swept supply |
| [imported-part](imported-part) | Band-pass filter | A part imported from a SPICE model file and kept in the project; its made-up op-amp clips at the supplies |
| [tunnel-diode](tunnel-diode) | A tunnel diode, and an oscillator with one | A part with a model in Verilog-A, kept in the project: its curve with a negative resistance, and the 30 MHz oscillation this keeps going. Needs ngspice 44 or later and [OpenVAF](../docs/architecture/05-simulators.md#verilog-a-models); Melange asks before it compiles the model |
| [current-sink](current-sink) | Op-amp and transistor | Parts and models from your LTspice library: LT1001, 2N3904, 1N4148 |
| [ltspice-import](ltspice-import) | Two RC stages | An LTspice schematic with a block: opened from *File > Open example*, or with *File > Import LTspice schematic* on `two-stage-filter.asc` |

## Where to look for a feature

| Feature | Example and profile |
|---|---|
| Operating point | transistor-curves, *Operating point* |
| DC sweep | transistor-curves, *Output curves* |
| Transfer function | transistor-curves, *Resistance of the diode*, against its current; opamp-stability, *Gain of the buffer at DC*, with its output resistance |
| S-parameters | rf-filter, *S-parameters* and *Against the inductor* |
| Smith chart | rf-filter, *Matching*; press N in any other plot of S-parameters |
| Temperature sweep | transistor-curves, *Diode over temperature* |
| AC, magnitude over phase | butterworth-filter, *Frequency response* |
| Bandwidth and stability margins | opamp-stability, *Loop gain* and *Loop gain against Cc*; control-loop, *Loop gain* |
| Nyquist plot | opamp-stability, *Nyquist plot*; press N in any other AC plot |
| Transient | rlc-resonance, *Step response* |
| Live plot | buck-converter, *Start-up* |
| Noise and what each part adds | audio-amplifier, *Noise* |
| Spectrum and distortion | audio-amplifier, *Distortion* and *Distortion against level* |
| Parameter sweeps | rlc-resonance, *Two sweeps at once*; buck-converter, *Duty cycle* |
| Random tolerances | audio-amplifier, *Tolerances at random*; butterworth-filter, *Component spread* |
| Worst case | audio-amplifier, *Worst-case bias* |
| Measurements | buck-converter, *Steady state*; ring-oscillator, *Oscillation* |
| Optimizer | rc-lowpass, *Bode* (part values); opamp-stability, *Loop gain* (a parameter); rf-filter, *S-parameters* (a cutoff and a match at once) |
| Expressions | transistor-curves, *Current gain*; rlc-resonance, *Impedance*; buck-converter, *Power* |
| Named expressions | real-passives, *Capacitors* and *Decoupling*; audio-amplifier, *Frequency response* |
| Parasitics | real-passives; buck-converter, *Steady state* |
| Coupled inductors | flyback-converter, *Switching* and *Coupling* |
| Function blocks | control-loop, *Step and load*; thermostat, *Warming up* |
| Logic parts | gate-driver, *Start, fault and stop* and *Dead time* |
| Digital signals | gate-driver, *Start, fault and stop* (`D(run)`) and *Dead time* (`D(late)`, `D(dead)`) |
| A voltage as a digital signal, and signals as a bus | gate-driver, *Dead time*: `drive` is high while `V(pwm)` is above 2.5 V, and `switches` shows both switches, which are never `11` |
| Buses | decade-counter, *Staircase*: `number` reads `count[3:0]` as a number. In *From 7 to 8*, the flip-flops change one after the other, so it goes through 6, 4 and 0 |
| ADC and DAC | adc-dac, *Sine* and *Transfer curve* |
| Code blocks in C++ | digital-buck, *Load step* and *Gains* (a parameter of the code, swept) |
| Code blocks in Verilog | sar-adc, *Sine*, *One conversion* and *Slow DAC* |
| Parts kept in the project | imported-part, tunnel-diode |
| Verilog-A models | tunnel-diode, *Current against voltage* and *Oscillator* |
| Sheets as blocks | butterworth-filter, ring-oscillator, opamp-stability |
| LTspice library parts | current-sink |

## Things to try

Some features need you to do something:

- **Compare runs:** run audio-amplifier, *Frequency response*. Change `RE1` from 100 to 220, run again, and draw the
  earlier run over the new one: right-click it in the Project pane.
- **Optimize:** in rc-lowpass, *Bode*, open the Optimize tab of the Simulation setup and press Optimize. Apply the values and run.
- **Probe:** after a run, press B on the schematic, then click a wire for its voltage or a part for its current. In butterworth-filter, double-click
  `X2` first and probe inside it.
- **Probe a bus:** run decade-counter, press B and click the thick wire: its four nets are plotted as one number.
- **Stop a run:** start buck-converter, *Start-up*, and cancel it halfway. The curve up to there stays.
- **See problems on the sheet:** delete a ground in rlc-resonance, or give `Q1` in audio-amplifier a model that does not
  exist, and run.
- **Edit and undo:** drag a part with its wires, change a value in the inspector, and undo both.

## Changing an example

The files are saved by Melange itself. A new example also goes in `ExampleProjects.All`, which fills the menu. After changing one, run the tests of `SampleProjectTests`
(`tests/Melange.Simulation.IntegrationTests`). They check that every profile makes a netlist without a complaint, that the
examples together still use every analysis, sweep, measurement and basic part, and, where LTspice is installed, that
every profile runs. Where ngspice is installed, they run in it too, and `tunnel-diode` where OpenVAF is as well.
