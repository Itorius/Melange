# Benchmarks

Run by hand, in Release, never in CI:

```sh
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- frames 10000000
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- lanes 1000000
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- --filter *
dotnet run -c Release --project benchmarks/Melange.Benchmarks -- write big.raw 10000000
```

- `frames` times the work behind a plot frame on a synthetic file with 10 million points.
- `lanes` times a plot frame with eight digital signals that change a million times each, and the bus they make together.
- `--filter *` runs the BenchmarkDotNet suite.
- `write` makes a synthetic LTspice raw file to open in the app. *View > Show frame time* shows the app's own timings.
