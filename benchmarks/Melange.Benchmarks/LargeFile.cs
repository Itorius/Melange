using Melange.Results;
using Melange.Results.LTspice;
using Melange.Testing;

namespace Melange.Benchmarks;

/// <summary>A synthetic raw file in the temp folder, written once per size and reused.</summary>
internal static class LargeFile
{
    public static string Path(int points)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"melange-bench-{points}.raw");
        if (!File.Exists(path))
        {
            SyntheticRaw.WriteTransient(path, points);
        }

        return path;
    }

    public static Dataset Open(int points) => LTspiceRawReader.Open(Path(points));
}
