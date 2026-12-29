<p align="center"><img src="assets/branding/icon-small.svg" width="96" alt="Melange icon"></p>

# Melange

Melange is a modern desktop frontend for existing SPICE simulators
(ngspice, LTspice, QSPICE, ...). It does not simulate anything itself: it lets you
draw a schematic, configure analyses, run the simulator of your choice and explore
the results in one consistent UI.

Status: **early implementation**. The headless pipeline works: a project can be netlisted,
simulated in LTspice and its results printed from the command line (milestone M1).

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```sh
dotnet build Melange.slnx
dotnet test --solution Melange.slnx
```

Tests run on Microsoft.Testing.Platform (opted in via `global.json`). Tests that need a real
simulator are marked `[Trait("Requires", "ltspice")]`, skip themselves when it is not installed,
and are excluded in CI (`--filter-not-trait "Requires=ltspice"`).

## Installer

```sh
pwsh build/pack.ps1 -Version 0.2.0
```

makes the Windows installer in `artifacts/releases`. Installed copies update themselves: see
[installer and updates](docs/architecture/12-releases.md).

## Desktop app

```sh
dotnet run --project src/Melange.App -- [results.raw]
```

The app is a waveform viewer for LTspice result files (File > Open, drag and drop, or a path
on the command line): pick vectors to plot, zoom with the wheel (Ctrl: x only, Shift: y only),
pan by dragging, right-drag to zoom to a box, double-click or Home to fit, C for cursors.
Stepped runs get a colour per step; AC results show magnitude and phase on a log axis.

*File > Import SPICE model file* turns a manufacturer's `.lib` or `.sub` file into parts in the Library pane;
*Settings > Model libraries* takes whole folders of them.
*File > Export* writes schematics as PDF, SVG or PNG or for LTspice (`.asc`), plots as images, and their data as CSV.

## Examples

[`samples`](samples/README.md) has a project for every feature: sweeps, noise, distortion, tolerances, blocks,
stability margins and more. They come with the app: *File > Open example*.

## Benchmarks

Run by hand, in Release, never in CI:

```sh
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- frames 10000000
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- --filter *
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- write big.raw 10000000
```

`frames` times the work behind a plot frame on a synthetic 10M-point file, `--filter *` runs
the BenchmarkDotNet suite, and `write` makes a synthetic LTspice raw file to open in the app
(View > Show frame time shows the app's own frame timings).

## Command line

```sh
dotnet run --project src/Melange.Cli -- netlist samples/rc-lowpass --profile Transient
dotnet run --project src/Melange.Cli -- run samples/rc-lowpass --profile Transient
dotnet run --project src/Melange.Cli -- optimize samples/rc-lowpass --profile Bode
dotnet run --project src/Melange.Cli -- export samples/rc-lowpass --output rc.asc
dotnet run --project src/Melange.Cli -- vectors <run folder>/netlist.raw --names "V(in),V(out)" --max-points 20
```

`run` and `optimize` need LTspice (found in its default install locations, or pass `--simulator-path`). Runs
are kept in the project's `.melange/runs/` folder. `optimize` prints the
values that reach the goals of the profile's Optimize tab, and changes the project only with `--save`. `export` makes an LTspice schematic with the symbols it needs next to it.

## AI agents (MCP)

An agent such as Claude can work in Melange over the [Model Context Protocol](https://modelcontextprotocol.io).

**In the open app**, where you see its changes at once and can undo them: switch it on under *Settings > AI agents* and
copy the command for Claude Code, or the configuration for another client. That is needed once: on Windows the address and the key stay the same when Melange restarts.

**Without the app**, `melange mcp --project <folder>` serves a project folder: the agent draws schematics, runs simulations,
measures the results and looks at pictures of both. It can work only in that folder, and changes are written
when it calls `save_project`. For Claude Code:

```sh
dotnet publish src/Melange.Cli -c Release -o artifacts/cli
claude mcp add melange -- <full path>/artifacts/cli/melange mcp --project <folder>
```

Clients with a configuration file take the same command:

```json
{ "mcpServers": { "melange": { "command": "<full path>/artifacts/cli/melange", "args": ["mcp", "--project", "<folder>"] } } }
```

[Automation and MCP](docs/architecture/10-automation-mcp.md) lists the tools and what an agent may not do.

## License

[MIT](LICENSE).

## Documentation

The architecture plan lives in [`docs/architecture`](docs/architecture/README.md).
Start with the [overview](docs/architecture/00-overview.md); the decisions that
still need an owner are collected in [open questions](docs/architecture/09-open-questions.md).
