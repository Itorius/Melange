# Melange

Melange is a modern desktop frontend for existing SPICE simulators
(ngspice, LTspice, QSPICE, ...). It does not simulate anything itself: it lets you
draw a schematic, configure analyses, run the simulator of your choice and explore
the results in one consistent UI.

Status: **early implementation** (milestone M0, skeleton).

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```sh
dotnet build Melange.slnx
dotnet test --solution Melange.slnx
```

Tests run on Microsoft.Testing.Platform (opted in via `global.json`).

## License

[MIT](LICENSE).

## Documentation

The architecture plan lives in [`docs/architecture`](docs/architecture/README.md).
Start with the [overview](docs/architecture/00-overview.md); the decisions that
still need an owner are collected in [open questions](docs/architecture/09-open-questions.md).
