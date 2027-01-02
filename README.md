<p align="center"><img src="assets/branding/icon-small.svg" width="96" alt=""></p>
<h1 align="center">Melange</h1>
<p align="center">A modern desktop frontend for SPICE simulators.</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/opamp-stability-dark.png">
    <img src="docs/images/opamp-stability-light.png" alt="An op-amp circuit in Melange's schematic editor, with its loop gain for four compensation capacitors plotted below it">
  </picture>
</p>

Draw a schematic, set up an analysis, run it and explore the results, all in one window. Melange has no simulation
engine of its own: it runs [LTspice](https://www.analog.com/en/resources/design-tools-and-calculators/ltspice-simulator.html),
or [ngspice](https://ngspice.sourceforge.io), which you install separately. QSPICE is planned.

> [!NOTE]
> Melange is at an early stage and is developed on Windows. Expect rough edges, and please
> [report what you find](https://github.com/Itorius/Melange/issues).

## Features

- **Schematics:** hierarchical sheets, buses, and parts from Melange's own library, from your LTspice
  installation or from a manufacturer's SPICE model file.
- **Analyses:** operating point, DC sweep, AC, transient, noise, transfer function and S-parameters, with parameter and temperature sweeps, measurements,
  random tolerances and worst case.
- **Verilog-A models:** use a transistor or diode model from its `.va` source, compiled with [OpenVAF](docs/architecture/05-simulators.md#verilog-a-models) for ngspice.
- **Part editor:** write a part of your own in SPICE or Verilog-A, and choose its symbol and where its pins are.
- **Function blocks:** gain, sum, integrator, transfer function in s, limiter, hysteresis and others, to draw a control loop as blocks.
- **Logic parts:** gates, a Schmitt trigger and flip-flops with a delay, to simulate digital control together with analog parts. On ngspice the nets between them are digital signals, with unknown and high impedance states, drawn as lanes below the voltages.
- **ADC and DAC:** turn a voltage into a number on a bus and back, with 2 to 24 bits, on ngspice 47 or later.
- **Code blocks:** write what a digital part does in [C++ or Verilog](docs/architecture/03-schematic-model.md#code-blocks), such as the controller of a converter, and ngspice runs it in the circuit.
- **Results:** live plots while a simulation runs, cursors, expressions, spectrum and distortion, Nyquist plots, Smith charts, gain and phase margin,
  and earlier runs drawn over the current one. Click a wire or a part to plot its voltage or current.
- **Optimizer:** finds part values that reach a goal, such as a cutoff frequency, from standard series if you like.
- **LTspice files:** import and export `.asc` schematics, and open any `.raw` file from LTspice or ngspice.
- **Export:** schematics as PDF, SVG or PNG, plots as images or PDF, data as CSV, and S-parameters as Touchstone files (`.s2p`).
- **AI agents:** an [MCP server](#ai-agents-mcp) lets an assistant such as Claude draw, simulate and measure.

Projects are plain JSON files that work well in git.

## What is supported

### By simulator

Each project picks its simulator. Drawing, plotting and exporting work the same with both.

| | LTspice | ngspice |
|---|---|---|
| **Operating point, DC sweep, AC, transient, noise, transfer function** | Yes | Yes |
| **S-parameters and noise figure of RF circuits** | No | Yes |
| **Function blocks** | Yes, except hysteresis, slew rate and limits of an integrator | Yes |
| **Logic parts** | Yes | Yes |
| **ADC and DAC** | No | Version 47 or later |
| **Sweeps, measurements, tolerances, worst case, optimizer** | Yes | Yes |
| **Live plots during a run** | Yes | Yes |
| **Opening `.raw` files** | Yes | Yes |
| **Parts from the LTspice library** | Yes | Only with LTspice installed too, and not those with encrypted models (most of Analog Devices' parts) |
| **Manufacturers' SPICE models** | Yes | Only if not encrypted, and some may not run |
| **Verilog-A models** | No | Yes, with OpenVAF installed (a compiled `.osdi` file needs only ngspice) |
| **Code blocks in C++** | No | Yes, with a C++ compiler, which the settings can install on Windows |
| **Code blocks in Verilog** | No | Yes, with Verilator and a C++ compiler, which the settings can install on Windows |
| **AC and noise at a list of frequencies** | Yes | No |
| **Ramping up the supplies (`startup`)** | Yes | No |
| **Waveforms from a file, repeated points, sines that stop** | Yes | No |
| **`.meas` with expressions, `.step` of a model's parameter** | Yes | No |
| **Compressed waveforms** | Optional | No, always exact |

Melange reports what ngspice cannot run in the Problems pane. [Simulator adapters](docs/architecture/05-simulators.md#ngspice) has
the details and the versions it was checked with.

### By operating system

| | Windows 10 and 11 (x64) | macOS | Linux |
|---|---|---|---|
| **Melange** | Installer | From source, untested | From source |
| **Automatic updates** | Yes | No | No |
| **Running LTspice** | Yes | Untested | No, also not under Wine |
| **Running ngspice** | Yes | Untested | Yes |
| **Compiling Verilog-A models** | Yes | No, its makers have no build for it | Yes |
| **Parts from the LTspice library** | Yes | Untested | No |
| **Installing simulators from the settings** | Yes | No, links to the download | No, links to the download |

## Install

Melange has an installer for Windows. On macOS and Linux, [build it from source](#build-from-source).

1. Download `Melange-<version>-Setup.exe` from the [latest release](https://github.com/Itorius/Melange/releases/latest)
   and run it. It needs no administrator rights and includes .NET. The installer is not signed, so Windows may warn
   about it: choose *More info*, then *Run anyway*.
2. Install LTspice if you do not have it. *Settings > Simulators* can download it from Analog Devices and open its
   installer. It can install ngspice too; pick it in the title bar, or under *Run on* in the Simulation setup pane of a project.

## First simulation

1. Choose *File > Open example > RC low-pass*.
2. Pick a simulation next to the run button, such as *Bode*, and press <kbd>F5</kbd>.
3. Press <kbd>B</kbd> and click a wire to plot its signal, or a part to plot its current.

There are [twenty-one examples](samples/README.md), which between them show every kind of analysis. *Help > Keyboard shortcuts*
lists the keys, and <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>P</kbd> finds any command.

## AI agents (MCP)

An agent can work in Melange over the [Model Context Protocol](https://modelcontextprotocol.io).

**In the open app**, you see its changes at once and can undo them. Switch it on under *Settings > AI agents*, which has
the command for Claude Code and the configuration for other clients. It is off by default and only reachable from your
own computer.

**Without the app**, the command line serves one project folder, and the agent can work only there:

```sh
dotnet publish src/Melange.Cli -c Release -o artifacts/cli
claude mcp add melange -- <full path>/artifacts/cli/melange mcp --project <folder>
```

<details>
<summary>Configuration for other clients</summary>

```json
{ "mcpServers": { "melange": { "command": "<full path>/artifacts/cli/melange", "args": ["mcp", "--project", "<folder>"] } } }
```

</details>

[Automation and MCP](docs/architecture/10-automation-mcp.md) lists the tools and what an agent may not do.

## Command line

The command line is built from source. It works on the same projects as the app:

```sh
dotnet run --project src/Melange.Cli -- run samples/rc-lowpass --profile Transient
dotnet run --project src/Melange.Cli -- optimize samples/rc-lowpass --profile Bode
dotnet run --project src/Melange.Cli -- netlist samples/rc-lowpass --profile Transient
dotnet run --project src/Melange.Cli -- export samples/rc-lowpass --output rc.asc
```

A project with Verilog-A models or code blocks needs `--allow-models` the first time, because they run as native code.

`run` and `optimize` use the simulator of the project, LTspice if it has none; `--simulator ngspice` picks another. `--help` lists every command and option.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```sh
git clone https://github.com/Itorius/Melange.git
cd Melange
dotnet run --project src/Melange.App
```

Run the tests with `dotnet test --solution Melange.slnx`. Those that need LTspice or ngspice are skipped when it is not installed.

- [Architecture](docs/architecture/README.md): how Melange is built, and the [roadmap](docs/architecture/08-roadmap.md)
- [Installer and updates](docs/architecture/12-releases.md): how a release is made
- [Benchmarks](benchmarks/README.md): plotting speed on large files

## License

Melange is released under the [MIT License](LICENSE). Its icons are from [Lucide](https://lucide.dev), under the
[ISC License](src/Melange.Controls/Theme/LUCIDE-LICENSE).

Melange is an independent project, not affiliated with or endorsed by Analog Devices. LTspice is not included and has its
own license.
