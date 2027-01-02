# 08 Roadmap and testing

## Built

| Area | What there is |
|---|---|
| Schematic editor | Drawing, undo, buses, blocks, parts from `melange-basic`, the installed LTspice and SPICE model files; parameters of sheets, and models and copies of imported parts in the project; parts written in SPICE or Verilog-A in the part editor ([03](03-schematic-model.md)) |
| Simulation | Operating point, DC, AC, transient, noise and transfer function on LTspice and ngspice, S-parameters with a Smith chart on ngspice; analog function blocks; logic parts, with digital signals on ngspice; ADC and DAC on ngspice 47; sweeps, measurements, tolerance runs ([04](04-netlisting.md)) |
| ngspice | Every analysis, sweeps, measurements and tolerance runs, picked for each project, and opening its raw files ([05](05-simulators.md#ngspice)) |
| Verilog-A models | Imported as parts, compiled with OpenVAF and run on ngspice ([05](05-simulators.md#verilog-a-models)) |
| Code blocks | Digital parts written in C++ or Verilog, compiled before a run and run on ngspice ([03](03-schematic-model.md#code-blocks)) |
| Results | Waveforms, also while a run goes on; digital signals and buses as lanes; cursors, expressions, Bode and Nyquist plots, spectra, noise, comparing runs, cross-probing ([06](06-results.md)) |
| Optimizer | Finds part values for a goal ([13](13-optimizer.md)) |
| Import and export | LTspice schematics, SPICE models, pictures, CSV, Touchstone ([07](07-file-formats.md)) |
| Installing LTspice and ngspice | From the settings, on Windows x64 ([05](05-simulators.md#provisioning)) |
| Automation | Command line and MCP server ([10](10-automation-mcp.md)) |
| Releases | Installer and updates for Windows ([12](12-releases.md)) |

## Planned

Without dates, and in no fixed order:

- **LTspice on Linux** through Wine, and installing LTspice on macOS and Linux from the settings.
- **QSPICE** backend, on Windows.
- **Packages for macOS and Linux**, and a signed Windows installer.

## Test strategy

| Layer | Approach |
|---|---|
| Units / geometry / expressions | xUnit, with property-based tests (FsCheck) where useful, such as units that are written and read back |
| Nets and checks | Small programmatic schematics, assert nets |
| Netlisting | **Golden files**: `tests/Melange.Netlist.Tests/golden/<case>/ltspice.net` and `ngspice.cir`; a test fails on any difference, and `MELANGE_UPDATE_GOLDENS=1` writes them anew |
| Raw / log readers | **Fixture files** of tiny circuits that LTspice and ngspice wrote, committed to the repository, with expected values |
| LTspice formats | `.asy`/`.asc`/`cmp` parser tests on small hand-written fixtures. No vendor library files are committed |
| Serialization | Round trips, saving again gives the same bytes, migrations |
| Installing simulators | Allowed addresses and the check of the hash, with fake downloads. CI also installs ngspice, the C++ compiler, Verilator and GHDL for real on Windows (`NgspiceInstallTests`, `CppInstallTests`, `VerilatorInstallTests`, `GhdlInstallTests`, only with `MELANGE_INSTALL_NGSPICE=1` and so on) |
| Simulator integration | Run a real LTspice or ngspice, marked `[Trait("Requires", "ltspice")]` or `"ngspice"`. CI runs those for ngspice, on Windows with the version Melange installs and on Linux with the one of Ubuntu; it has no LTspice. Those that also need OpenVAF are marked `"openvaf"` and run by hand |
| UI | View-model tests; Avalonia.Headless for the canvas, its tools and whole walks through the app |
| Architecture | Dependency rules from [02](02-solution-layout.md) and theme rules from [11](11-design-system.md) |
| MCP | The tools called through an MCP client; golden file of the tool schemas |
| Performance | BenchmarkDotNet, run by hand ([benchmarks](../../benchmarks/README.md)) |
