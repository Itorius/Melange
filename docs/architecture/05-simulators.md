# 05 Simulator adapters

Melange drives LTspice and ngspice. What is the same for both is kept apart from them. A project says which one it runs
on, LTspice when it says nothing. It is picked in the Simulation setup pane or by an AI agent (`set_simulator`), and is not an undo step;
the command line can use another one for a run (`--simulator ngspice`). The schematic is the same for both.

## Abstraction

```csharp
public interface ISimulatorBackend
{
    string Id { get; }                            // "ltspice", "ngspice"
    string DisplayName { get; }
    INetlistDialect Dialect { get; }

    // Finds installations, the one the user configured first.
    Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken cancellationToken);

    ISimulationRun CreateRun(SimulationRequest request);
    Dataset OpenResults(ResultFiles files);
    bool CanReadResults(string path);             // for result files opened on their own
}

public interface ISimulationRun : IAsyncDisposable
{
    RunFolder Folder { get; }
    IAsyncEnumerable<SimulationEvent> RunAsync(CancellationToken cancellationToken);
}

public sealed record SimulationRequest(
    SimulatorInstallation Installation, NetlistArtifact Netlist, RunFolder Folder,
    string ProfileName, SimulationRunOptions Options);        // timeout, live results, extent
```

A run reports `SimulationEvent`s in order: `Started`, `Progress`, `LogLine`, `LiveData` (the results so far), `DiagnosticRaised`
and, always last, `Completed` with the outcome and the files.

`SimulationService` and `RunController` in `Melange.Application` sit above the backends. The service netlists the snapshot, creates the
run folder, starts the backend, forwards its events, maps simulator errors back through the source map and opens the results.
The controller runs one simulation at a time for a project and knows when results are older than the schematic.

## Process transport

`ProcessRunner` in `Melange.Simulation` runs a simulator:

- The working directory is the run folder. Output is captured as log lines.
- Cancelling, or a timeout, kills the whole process tree. On Windows the process is in a **Job Object** with kill-on-close, so a
  simulator does not survive a crash of Melange.
- Reading the log is the backend's job.

With `SimulationRunOptions.LiveResults`, the backends look at the raw file every `LiveInterval` (250 ms) while the simulator writes it and
report the results so far, see [live data](06-results.md#live-data). `RunExtent` (what the run is going to cover) turns the last point
into a progress fraction.

## Backends

### LTspice

- **Command:** batch mode, `LTspice -b netlist.net`, writes `netlist.raw` and `netlist.log` next to the netlist. Checked with
  LTspice 26.2.1 on Windows.
- **Detection** (`LTspiceLocator`): the location from the settings, then the usual places. On Windows these are
  `%LOCALAPPDATA%\Programs\ADI\LTspice`, `Program Files\ADI\LTspice` and `Program Files\LTC\LTspiceXVII`; on macOS
  `/Applications/LTspice.app` and the same in the home folder. There is no detection on Linux, since LTspice needs Wine there and
  Melange does not start it that way yet.
- It also reports the folder of LTspice's library, which the `ltspice` library source reads
  ([03](03-schematic-model.md#component-library-sources)).
- **Results:** the raw file ([06](06-results.md)). The values of `.meas` and `.step` come from the log.

### ngspice

- **Command:** batch mode, `ngspice -b -r netlist.raw -o netlist.log netlist.cir`. A `.spiceinit` in the run folder asks for binary
  results and LTspice compatibility (`ngbehavior=ltpsa`), and keeps the user's own start-up file out of the run. Checked with
  ngspice 42, 45.2 and 47 on Linux, and with 47 on Windows.
- **Versions 43 to 45** swap the two frequencies of `SFFM`. A run with one of them warns about it (`NgspiceVersions`).
- **Before version 47** the converters take one bit only, so a circuit with an [ADC or a DAC](04-netlisting.md#adc-and-dac) is refused before the run.
- **Detection** (`NgspiceLocator`): the given location, then `PATH`, then the usual places. On Windows it is `ngspice_con.exe`, since
  `ngspice.exe` opens a window.
- **Errors** in the log are put on the parts they name (`NgspiceLog`).
- **Code models:** function blocks need `analog.cm` and logic parts also `digital.cm`, which ngspice loads when it starts. When an installation
  lacks them, a run with such a part says so. Other circuits run without it.
- **Digital nets:** ngspice leaves them out of the raw file. It can write them to a VCD file when the run is over, but only by a
  command (`eprvcd`). So a circuit with digital nets is run by a command file that Melange writes, `netlist.control`: it loads the netlist, runs
  it and writes `netlist.vcd`, 93 signals at a time (`NgspiceCommands`). Circuits without digital nets run as before.
  - Commands in the user's text and in models are still refused, and the names that go into the file are checked.
  - ngspice ends such a run with code 0 also when the circuit failed. So a run counts as successful when the log has no error and ends with a line of
    Melange's, and the results are there.
  - The times in the file are rounded to about a thousandth of the time step.
  - Only an operating point, a DC sweep and a transient have digital signals. Saving or measuring one in another analysis gives a warning.
- **Steps:** every step of a sweep or tolerance run is a run of ngspice, with up to eight at a time. Their results are joined in one raw
  file and one log. The timeout and cancelling are for all of them together. When a step fails, the run counts as failed and
  names the step, but the others are kept, and so is the netlist of the step (`netlist.step3.cir`).
- **Checked against LTspice:** `SimulatorComparisonTests` runs the samples, and a circuit with every waveform, and compares the
  steps, signals and measurements with those LTspice 26.2.1 gave (`tests/fixtures/comparison`). Averages and RMS values are within 2 %.
  Single points of a fast switching circuit are not compared, since the two choose other time steps.
- **S-parameters** (`.sp`) exist only here. LTspice's `.net` works on an AC analysis with one source and one load and has other names,
  so a profile with S-parameters is an error in LTspice that says to choose ngspice. ngspice counts ports in every analysis, so a port
  is written as one (`portnum 1 z0 50`) only for S-parameters, and else as a source with a resistor without noise.
- **Time axis:** when a transient is saved from a time on, LTspice's results start at 0 and ngspice's at that time. Melange starts both at 0, and
  the times in its measurements refer to that axis.
- **Before a run**, the problems list already names the parts ngspice cannot run (`INetlistDialect.CheckParts`) when the project runs on it.
- **LTspice's models:** when LTspice is installed too, circuits on ngspice can use its library. `LTspiceModelLibrary` reads the models
  where they are, and `LTspiceModelText` writes the ones a circuit uses into its netlist, in ngspice's words: the standard diodes and
  transistors, and the parts whose models are not encrypted. LTspice's idealized diodes, switches, transconductance amplifiers, varistors,
  Schmitt triggers, gates and flip-flops become `B` sources and switches with the curves and edges measured in LTspice 26.2.1. Nothing of it
  is kept in a project or in this repository.
  - An error on the part says why it cannot work: its model is encrypted (most of Analog Devices' parts are), or uses something that
    is not written for ngspice yet, such as a state machine.
  - ngspice's own defaults for power MOSFETs are replaced by LTspice's, and `reltol` is set to 1e-4 (1e-5 with single diodes and
    transistors only) unless the profile sets it. With ngspice's 1e-3, diodes turn off late and some op-amps get a wrong operating point.
  - Small power MOSFETs, of which the models of amplifiers and regulators are made, become `B` sources too. ngspice's own have a body
    diode and a subthreshold current that LTspice's do not, which made some parts wrong by more than half.
  - Compared part by part with LTspice 26.2.1, nearly all standard models are within 5 %, and so are nine in ten of the parts that can be
    written. The comparison drives most parts with a sine on every pin, which is harder than a real circuit: most of the parts that
    differ or stop with an error there (*timestep too small*) agree in an ordinary one.
  - A warning says when a model has parameters that ngspice does not know, or noise that is not in the results.
- **Only in LTspice**, and an error or a warning in ngspice: `startup`, lists of frequencies, sines that stop after a number of cycles,
  PWL from a file or with repeats, `.step` of a model's parameter, `.meas` with expressions, `.ic` in an operating point, and options
  ngspice does not know. The current of a transistor's substrate and the flux of an inductor are not in the results.

ngspice also exists as a shared library that reports data while it runs, but it has global state, and a fatal error takes its process
down. So it would run in a worker process, never in the UI's.

### Verilog-A models

A part can have its model in Verilog-A, the language of the published transistor models (BSIM-CMG, PSP, HICUM). Only ngspice runs them. It loads
a compiled model, an `.osdi` file, with its `osdi` command. The compiler is [OpenVAF](https://fides.fe.uni-lj.si/openvaf/), in its maintained version
OpenVAF-Reloaded. It is under the GPL, so it stays a program of its own that Melange starts and does not bring along.

- **Import** ([03](03-schematic-model.md#imported-model-files)) takes the `.va` source or an `.osdi` file. `VerilogASource` reads the pins and parameters from the source, with a preprocessor
  of its own, and `OsdiFile` reads them from the bytes of a compiled one, so **nothing is compiled or loaded to show a part**.
- **Before a run** (`VerilogAModels`), Melange asks about the models that came with the project and compiles what has to be. A compiled model is kept in the user's
  own state folder (`compiled-models`), under the hash of its source and the compiler, so it is compiled again only when one of them changes. Mistakes are reported on
  the part with their file and line.
- **The run folder** gets a copy of each compiled model (`model1.osdi`) for the time of the run, and the `osdi` lines are in the `.spiceinit` that Melange writes.
  The user's text still cannot have `.control` or `osdi`.
- **In the netlist** the part is a device with the letter `N`. Most parameters belong to the model there and not to the device, so each part gets a `.model` of its own, unless it names one of the
  project. A model with more than 60 parameters, as the published ones have, is given them that way: put the manufacturer's `.model` line in the project, with the module's name as its type.
- **Names:** ngspice would take a module called `diode` or `bsim4` for its own device. Such a module is called `melange_diode` in what is compiled, and a `.model` line
  has to say so; the description of the part's `model` has the name to use.

**Consent.** A compiled model is native code with the rights of the user. So the models that come with a project are not compiled or loaded before the user agrees, in a question that names them.

- The yes counts for that content (its SHA-256), and is kept in `trusted-models.txt` in the user's state folder. A model that changes is asked about again. A project cannot bring its own permission along.
- The user's own model files, which they added in the settings, need no question, also as a copy in a project.
- The command line asks nothing: it refuses, unless it is started with `--allow-models`. An AI agent can't agree for the user; its run fails and says to run in Melange once.
- A project keeps the source, never a compiled file, so it also works on another system.

**Versions.** An `.osdi` file is for one system, one processor and one version of its interface. Melange checks them before the run and says what does not fit:

| Interface | ngspice |
|---|---|
| OSDI 0.3 | 39 or later |
| OSDI 0.4 | 44 or later |
| OSDI 0.5 | 48 or later |

OpenVAF-Reloaded has builds for each. Melange installs the last one for 0.4, which fits the ngspice 47 it installs. The ngspice 42 of Ubuntu 24.04 needs one for 0.3.

**Linking.** OpenVAF calls a linker. On Linux that is `ld`, from the package binutils. On Windows it is the one of Visual Studio's C++ build tools. Where that is missing, Melange has it
use a `gcc`, if there is one: [w64devkit](https://github.com/skeeto/w64devkit) in `C:\w64devkit`, `%LOCALAPPDATA%\Programs` or `PATH`, MSYS2, or the one in CLion.

Checked with BSIM-CMG and PSP 103.7 and the parameters that come with ngspice, and by reading the parts of 38 published models from both their source and their compiled file.

### Code blocks

The [code blocks](03-schematic-model.md#code-blocks) of a project are native code as well, and `CodeBlocks` prepares them in the same way as `VerilogAModels` prepares models:

- **Before a run** each source is compiled with the [C++ compiler](#c-compiler), together with `melange_host.h`, the wrapper between `melange::Block` and what ngspice calls. What was built
  is kept in the user's state folder, so only what changed is built again. Without a compiler the message says so, with a button to the settings.
- **Blocks in Verilog** go through [Verilator](#verilator) first.
- **Mistakes** are reported on the block, with the file and line.
- **The run folder** gets a copy of the library for each block (`melange_code_1.so`) for the time of the run.
- **A crash** in the code ends ngspice, which is a process of its own, and not Melange. The wrapper catches exceptions and signals, and the run fails with a message that names the block.
- **Safety:** the only `d_cosim` that gets through `NgspiceSafety` is the one that Melange wrote, with the files that it put there.

**Consent.** The code of a project that came from elsewhere is not compiled or run before the user agrees. Unlike for a model, the yes counts for the folder of the project and not for the
content, because code is changed and run again many times. So it also covers what comes into that folder later, for example through version control. It is kept in `trusted-models.txt` too, never
in the project. Code that the user writes in Melange, and the examples that come with it, need no question. The command line needs `--allow-models`, and an AI agent can't agree.

### Adding a simulator

Implement `ISimulatorBackend` with a dialect and a reader for its result files, and add it to `KnownSimulators` and the services of the app, and to the CLI. A new project
`Melange.Simulators.<Name>` keeps it apart; the dependency rules allow it already.

QSPICE is planned.

## C++ compiler

The [code blocks](#code-blocks) are compiled to a library that ngspice loads. The compiler is a program of its own, as OpenVAF is.

- `CppLocator` looks for `g++` and `clang++`: first at the location in the settings, then in `PATH`, then in the usual folders. On macOS it leaves out `/usr/bin`, where there are
  stand-ins that open a window when nothing is installed.
- `CppCompiler` tries a compiler before it is used, with a small library. On Windows it also asks what system it makes programs for: ngspice needs x86_64 and MinGW, so the compilers of
  Cygwin and Visual Studio are of no use. The first one that works is taken. One that the user entered is always taken, and the settings say what is wrong with it.
- The linker of MinGW works with the code page of Windows, so it fails in a folder with letters that are not in it, such as `č` on an English Windows (seen with w64devkit 2.12.1). The settings
  say so. Files are given to the compiler by relative names for the same reason.
- `CppCompiler.Arguments` links the compiler's own libraries into the result, as ngspice would not find them. On Linux `-Bsymbolic` keeps the code of two blocks apart.

## Verilator

[Verilator](https://verilator.org) turns Verilog into C++, which the C++ compiler then builds. It is a program of its own as well.

- `VerilatorLocator` looks for `verilator_bin`, the program itself: at the location in the settings, in `PATH` and in the usual folders. What is called `verilator` is a Perl script, which Windows
  cannot start.
- The script also says where Verilator's library is (`VERILATOR_ROOT`), so Melange looks for it around the program and tells it. On Windows it does so with `/`: of a path with
  backslashes only, Verilator cannot read one with a space (seen with 5.054).
- `Verilator` tries it with a small module before it is used. It has to be version 5 or later; Ubuntu 24.04 has 5.020.
- `VerilogCompiler` builds a block: Verilator makes a class of the module, the compiler takes it together with `melange_verilog.h`, which makes a `melange::Block` of any such class, and from there on it is a code
  block as in C++. The part of Verilator's library that every block needs takes longer than a module, so it is built once and kept.
- Steps back work as in C++: the class can save its state (`--savable`), here to memory.
- Verilator's functions for `$finish`, `$stop` and errors are replaced, as its own would end ngspice.
- Its warnings on style and widths are not shown.

## GHDL

[GHDL](https://ghdl.github.io/ghdl) turns VHDL into Verilog (`ghdl synth --out=verilog`), which can then go the way of a Verilog block. It is a program of its own too. **Melange finds and
installs it; blocks in VHDL themselves are not there yet** (issue #209).

- `GhdlLocator` looks for it at the location in the settings, in `PATH` and in the usual folders. Any of its back-ends (mcode, LLVM, GCC) will do.
- `Ghdl` tries it with a small entity before it is used, as old versions and some builds cannot write Verilog. Ubuntu 24.04 has 4.1.0, which can.
- Only VHDL that could become hardware can be turned into Verilog: nothing waits for a time, and signals are not of type `real`.

## Provisioning

Melange bundles no simulator. While LTspice, ngspice or a compiler is not found, *Settings > Simulators* offers to install it, and the message when
Run does not find the simulator leads there. **This works on Windows (x64).**

- `SimulatorInstaller` downloads the installer named in `LTspiceDownloads`, only over HTTPS and only from analog.com, checks its
  pinned SHA-256, and opens it with `msiexec /i`. A download that fails the check is never run.
- The user goes through the vendor's installer and accepts its licence there. Melange never accepts it for them.
- LTspice is looked for again when the installer closes. LTspice unpacks its library itself, so its parts are added when Melange's
  window is next activated after that, without a restart (`InstalledLibraries`).
- ngspice comes as a `.7z` archive from its project at sourceforge.net (`NgspiceDownloads`), checked the same way and unpacked to
  `%LOCALAPPDATA%\Programs\Spice64`, with its licences. A folder that is there already is left alone.
- OpenVAF comes as a `.zip` from fides.fe.uni-lj.si, where its makers publish it (`OpenVafDownloads`), and is unpacked to `%LOCALAPPDATA%\Programs\OpenVAF`. It needs the
  Visual C++ Redistributable, which most computers have. Linux gets the link, and macOS too, for which there is no build.
- A C++ compiler comes as w64devkit, one archive from its releases on GitHub (`CppDownloads`), unpacked to `%LOCALAPPDATA%\Programs\w64devkit`. GitHub sends its files
  from another host, which is allowed by name (`FileDomain`). The archive could unpack itself when it is run, which Melange does not do. Linux and macOS get the command that installs one.
- Verilator for Windows is from the Python package [`verilator`](https://pypi.org/project/verilator/) (`VerilatorDownloads`), a zip archive of 6 MB, whose folder `verilator` goes to
  `%LOCALAPPDATA%\Programs\verilator`. Python is not needed. Verilator's authors publish no program for Windows; this build is by dau-dev, who are not part of them, and the settings say so.
- GHDL for Windows is the zip archive of its own releases on GitHub with the mcode back-end and UCRT (`GhdlDownloads`), 24 MB, unpacked to `%LOCALAPPDATA%\Programs\ghdl`. It needs no compiler.
  Homebrew has disabled its package for macOS, so the settings lead to the releases there.
- The version and its hash are in the code, so a newer simulator is offered after a Melange update.
- macOS gets a link to LTspice's download page. The package is replaced under one address, so it has no
  hash to pin, and it is signed with the Developer ID of a person, not of Analog Devices (seen with
  26.2.1), so the signature does not say that the package is theirs.
- Linux gets the link too (ngspice is in the package managers of both), and so does Windows on Arm, which the installer refuses.

An LTspice or ngspice installed in another place can be entered in the settings.

## Run folders

Every run gets a folder in the project:

```
<project>/.melange/runs/2026-12-17T10-21-33_tran-startup_ltspice/
    netlist.net
    netlist.log
    netlist.raw
    run.json        simulator id + version, profile, snapshot hash, timings, outcome
```

- Runs are reproducible and inspectable (the user can open the netlist).
- Runs are kept until the user deletes them in the Project pane, which lists them under their profile.
- The optimizer's runs are in `.melange/optimizer/` and are deleted when they are read ([13](13-optimizer.md)).
