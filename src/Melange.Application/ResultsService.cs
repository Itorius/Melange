using System.Globalization;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Simulation;

namespace Melange.Application;

/// <summary>A vector's name, kind and size, for listings.</summary>
public sealed record VectorInfo(string Name, VectorKind Kind, string Unit, int Points, bool IsComplex);

/// <summary>Reading results for front ends: listing vectors and sampling them.</summary>
public static class ResultsService
{
    /// <summary>
    /// Opens any result file a registered simulator can read, with the log next to it if there is
    /// one; null when no simulator recognises it.
    /// </summary>
    public static Dataset? Open(string rawFile, SimulatorRegistry simulators)
    {
        ArgumentNullException.ThrowIfNull(rawFile);
        ArgumentNullException.ThrowIfNull(simulators);
        var backend = simulators.All.FirstOrDefault(b => b.CanReadResults(rawFile));
        if (backend is null)
        {
            return null;
        }

        // "x.v2.raw" and "x.v2.op.raw" both belong to "x.v2.log".
        var full = Path.GetFullPath(rawFile);
        var stem = full.EndsWith(".op.raw", StringComparison.OrdinalIgnoreCase) ? full[..^".op.raw".Length]
            : full.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) ? full[..^".raw".Length]
            : Path.ChangeExtension(full, null);
        var log = stem + ".log";
        return backend.OpenResults(new ResultFiles(stem, File.Exists(log) ? log : null, [rawFile]));
    }

    public static IReadOnlyList<VectorInfo> ListVectors(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        return [.. (plot.Scale is null ? plot.Vectors : plot.Vectors.Prepend(plot.Scale)).Concat(plot.Digital.Select(d => plot.Find(d.Name)!))
            .Select(v => new VectorInfo(v.Name, v.Kind, v.Unit, v.Length, v.IsComplex))];
    }

    /// <summary>
    /// Indices of at most <paramref name="maxPoints"/> evenly spread points: all of them when there
    /// are few enough, otherwise the first, the last and points between (just the last when
    /// <paramref name="maxPoints"/> is 1).
    /// </summary>
    public static IReadOnlyList<int> SampleIndices(int points, int maxPoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(points);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPoints, 1);
        if (points <= maxPoints)
        {
            return [.. Enumerable.Range(0, points)];
        }

        if (maxPoints == 1)
        {
            return [points - 1];
        }

        return [.. Enumerable.Range(0, maxPoints).Select(i => (int)Math.Round(i * (double)(points - 1) / (maxPoints - 1))).Distinct()];
    }

    /// <summary>
    /// Linear interpolation of a real vector at scale value <paramref name="x"/> within one step;
    /// null outside the step's range and for complex vectors (interpolate their magnitude or
    /// phase instead).
    /// </summary>
    public static double? ValueAt(Plot plot, ResultVector vector, double x, int step = 0)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(vector);
        if (plot.Scale is null || vector.IsComplex || step < 0 || step >= plot.Steps.Count)
        {
            return null;
        }

        var range = plot.Steps[step];
        if (vector.Storage is DigitalStorage digital && range.Count > 0)
        {
            double a = plot.Scale[range.Start], b = plot.Scale[range.Start + range.Count - 1];
            return x >= Math.Min(a, b) && x <= Math.Max(a, b) && digital.Signal.Runs[range.Index].At(x) is { } state ? state.ToNumber() * digital.High : null;
        }

        if (range.Count == 1)
        {
            return plot.Scale[range.Start] == x ? vector[range.Start] : null;
        }
        for (var i = range.Start + 1; i < range.Start + range.Count; i++)
        {
            double x0 = plot.Scale[i - 1], x1 = plot.Scale[i];
            if (x >= Math.Min(x0, x1) && x <= Math.Max(x0, x1))
            {
                var t = x1 == x0 ? 0 : (x - x0) / (x1 - x0);
                return vector[i - 1] + (t * (vector[i] - vector[i - 1]));
            }
        }

        return null;
    }

    public static string Format(double value) => value.ToString("G9", CultureInfo.InvariantCulture);
}
