using Melange.Analysis;

namespace Melange.Application.Optimization;

/// <summary>The values parts are sold in (IEC 60063).</summary>
public static class PreferredSeries
{
    private static readonly int[] E24 = [10, 11, 12, 13, 15, 16, 18, 20, 22, 24, 27, 30, 33, 36, 39, 43, 47, 51, 56, 62, 68, 75, 82, 91];

    /// <summary>The mantissas of a series, as three-digit numbers.</summary>
    private static int[] Mantissas(PreferredValues series) => series switch
    {
        PreferredValues.E6 => [.. E24.Where((_, i) => i % 4 == 0).Select(m => m * 10)],
        PreferredValues.E12 => [.. E24.Where((_, i) => i % 2 == 0).Select(m => m * 10)],
        PreferredValues.E24 => [.. E24.Select(m => m * 10)],
        PreferredValues.E96 => [.. Enumerable.Range(0, 96).Select(i => (int)Math.Round(100 * Math.Pow(10, i / 96.0)))],
        _ => throw new ArgumentOutOfRangeException(nameof(series), series, "Not a series."),
    };

    /// <summary>The values of a series from <paramref name="min"/> to <paramref name="max"/>, in order; <paramref name="min"/> must be above zero.</summary>
    public static double[] Between(PreferredValues series, double min, double max)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(min);
        var mantissas = Mantissas(series);
        var values = new List<double>();
        for (var decade = (int)Math.Floor(Math.Log10(min)) - 2; decade <= (int)Math.Ceiling(Math.Log10(max)); decade++)
        {
            foreach (var mantissa in mantissas)
            {
                // Decimal text, so that 4.7k is exactly what "4.7k" reads as.
                var value = double.Parse(FormattableString.Invariant($"{mantissa}e{decade}"), System.Globalization.CultureInfo.InvariantCulture);
                if (value >= min * (1 - 1e-9) && value <= max * (1 + 1e-9))
                {
                    values.Add(value);
                }
            }
        }

        return [.. values];
    }
}
