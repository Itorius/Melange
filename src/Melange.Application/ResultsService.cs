using System.Globalization;
using Melange.Results;

namespace Melange.Application;

/// <summary>A vector's name, kind and size, for listings.</summary>
public sealed record VectorInfo(string Name, VectorKind Kind, string Unit, int Points, bool IsComplex);

/// <summary>Reading results for front ends: listing vectors and sampling them.</summary>
public static class ResultsService
{
    public static IReadOnlyList<VectorInfo> ListVectors(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        return [.. (plot.Scale is null ? plot.Vectors : plot.Vectors.Prepend(plot.Scale))
            .Select(v => new VectorInfo(v.Name, v.Kind, v.Unit, v.Length, v.IsComplex))];
    }

    /// <summary>
    /// Indices of at most <paramref name="maxPoints"/> evenly spread points, always including the
    /// first and last (all points when there are few enough).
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

        return [.. Enumerable.Range(0, maxPoints).Select(i => (int)Math.Round(i * (points - 1) / (double)(maxPoints - 1))).Distinct()];
    }

    /// <summary>Linear interpolation of <paramref name="vector"/> at scale value <paramref name="x"/> within one step.</summary>
    public static double? ValueAt(Plot plot, ResultVector vector, double x, int step = 0)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(vector);
        if (plot.Scale is null || step < 0 || step >= plot.Steps.Count)
        {
            return null;
        }

        var range = plot.Steps[step];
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
