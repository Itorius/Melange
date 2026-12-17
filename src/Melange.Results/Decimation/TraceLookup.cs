namespace Melange.Results.Decimation;

/// <summary>
/// Point lookups on one step of a trace (for cursors): the sample nearest an x, and the value at an
/// x between samples. O(log n): the scale must be monotonic within the step, rising or falling.
/// </summary>
public static class TraceLookup
{
    /// <summary>The index of the sample whose x is nearest <paramref name="x"/>; -1 when the step is empty.</summary>
    public static int NearestSample(TraceSamples source, int start, int count, double x)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (count <= 0 || double.IsNaN(x))
        {
            return -1;
        }

        var end = start + count;
        var rising = source.X(end - 1) >= source.X(start);
        // The first sample at or past x in the scale's direction; the nearest is it or the one before.
        var i = rising ? Decimator.LowerBound(source, start, end, x) : Decimator.FirstAtOrBelow(source, start, end, x);
        if (i == end)
        {
            return end - 1;
        }

        if (i == start)
        {
            return start;
        }

        return Math.Abs(source.X(i) - x) < Math.Abs(source.X(i - 1) - x) ? i : i - 1;
    }

    /// <summary>
    /// The plotted value at <paramref name="x"/>, linearly interpolated between the samples around
    /// it; null outside the step's x range.
    /// </summary>
    public static double? ValueAt(TraceSamples source, int start, int count, double x)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (count <= 0 || double.IsNaN(x))
        {
            return null;
        }

        var end = start + count;
        double first = source.X(start), last = source.X(end - 1);
        if (x < Math.Min(first, last) || x > Math.Max(first, last))
        {
            return null;
        }

        var rising = last >= first;
        var i = rising ? Decimator.LowerBound(source, start, end, x) : Decimator.FirstAtOrBelow(source, start, end, x);
        var x1 = source.X(i);
        if (x1 == x || i == start)
        {
            return source.Y(i);
        }

        var x0 = source.X(i - 1);
        double y0 = source.Y(i - 1), y1 = source.Y(i);
        return x1 == x0 ? y1 : y0 + ((x - x0) / (x1 - x0) * (y1 - y0));
    }
}
