using BenchmarkDotNet.Running;
using Melange.Benchmarks;
using Melange.Testing;

// melange-benchmarks write <file.raw> <points>   writes a synthetic transient raw file
// melange-benchmarks frames [points]             quick frame-time check (decimate + paint)
// melange-benchmarks lanes [changes]             quick frame-time check of digital signals
// melange-benchmarks schematic                   quick frame-time check of a 2,000-part schematic
// melange-benchmarks [BenchmarkDotNet args]      the full benchmarks, e.g. --filter *
switch (args)
{
    case ["write", var path, var points]:
        SyntheticRaw.WriteTransient(path, int.Parse(points, System.Globalization.CultureInfo.InvariantCulture));
        Console.WriteLine($"Wrote {path} ({new FileInfo(path).Length / (1024 * 1024)} MB).");
        return 0;
    case ["frames", ..]:
        return FrameCheck.Run(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 10_000_000);
    case ["lanes", ..]:
        return LaneFrameCheck.Run(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 1_000_000);
    case ["schematic"]:
        return SchematicFrameCheck.Run();
    default:
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        return 0;
}
