using BenchmarkDotNet.Running;
using Melange.Benchmarks;
using Melange.Testing;

// melange-benchmarks write <file.raw> <points>   writes a synthetic transient raw file
// melange-benchmarks frames [points]             quick frame-time check (decimate + paint)
// melange-benchmarks [BenchmarkDotNet args]      the full benchmarks, e.g. --filter *
switch (args)
{
    case ["write", var path, var points]:
        SyntheticRaw.WriteTransient(path, int.Parse(points, System.Globalization.CultureInfo.InvariantCulture));
        Console.WriteLine($"Wrote {path} ({new FileInfo(path).Length / (1024 * 1024)} MB).");
        return 0;
    case ["frames", ..]:
        return FrameCheck.Run(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 10_000_000);
    default:
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        return 0;
}
