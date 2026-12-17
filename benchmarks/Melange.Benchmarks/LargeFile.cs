using Melange.Results;
using Melange.Results.LTspice;
using Melange.Testing;

namespace Melange.Benchmarks;

/// <summary>A synthetic raw file in the temp folder, written once per size and reused.</summary>
internal static class LargeFile
{
    public static string Path(int points)
    {
        // Written under a temporary name and renamed when complete, so a cancelled run leaves no
        // half-written file to be reused; the size check catches an old generator's output.
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"melange-bench-{points}.raw");
        if (!File.Exists(path) || new FileInfo(path).Length < (long)points * 20)
        {
            var partial = path + ".partial";
            SyntheticRaw.WriteTransient(partial, points);
            File.Move(partial, path, overwrite: true);
        }

        return path;
    }

    public static Dataset Open(int points) => LTspiceRawReader.Open(Path(points));
}
