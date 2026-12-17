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

## Desktop app

```sh
dotnet run --project src/Melange.App -- [results.raw]
```

The app currently opens LTspice result files (File > Open, drag and drop, or a path on the
command line); the waveform viewer is being built in milestone M2.

## Command line

```sh
dotnet run --project src/Melange.Cli -- netlist samples/rc-lowpass --profile Transient
dotnet run --project src/Melange.Cli -- run samples/rc-lowpass --profile Transient
dotnet run --project src/Melange.Cli -- vectors <run folder>/netlist.raw --names "V(in),V(out)" --max-points 20
```

`run` needs LTspice (found in its default install locations, or pass `--simulator-path`). Runs
are kept in the project's `.melange/runs/` folder.

## License

[MIT](LICENSE).

## Documentation

The architecture plan lives in [`docs/architecture`](docs/architecture/README.md).
Start with the [overview](docs/architecture/00-overview.md); the decisions that
still need an owner are collected in [open questions](docs/architecture/09-open-questions.md).
