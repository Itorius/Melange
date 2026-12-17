namespace Melange.Results.Decimation;

/// <summary>
/// Turns the samples of a trace in a visible x range into at most four points per pixel column:
/// the first and last sample and the min and max between them, which draws the same picture as
/// every sample would (docs/architecture/06-results.md). When there are few samples it returns
/// them all. The samples just outside the range are included so lines reach the edges.
/// </summary>
public static class Decimator
{
    /// <summary>
    /// Decimates the samples <c>[start, start + count)</c> (one step of a stepped run) into
    /// <paramref name="output"/>.
    /// </summary>
    /// <param name="pyramid">The trace, with its min/max pyramid.</param>
    /// <param name="start">First sample of the step.</param>
    /// <param name="count">Samples in the step.</param>
    /// <param name="edges">
    /// The x boundaries of the pixel columns, increasing: <c>columns + 1</c> values. Column k holds
    /// the samples with <c>edges[k] &lt;= x &lt; edges[k + 1]</c> (the last one also includes its right edge).
    /// They need not be evenly spaced, so a log axis works too.
    /// </param>
    /// <param name="output">Receives the points; cleared first.</param>
    public static void Decimate(MinMaxPyramid pyramid, int start, int count, ReadOnlySpan<double> edges, TracePoints output)
    {
        ArgumentNullException.ThrowIfNull(pyramid);
        ArgumentNullException.ThrowIfNull(output);
        var source = pyramid.Source;
        CheckRange(source, start, count);
        if (edges.Length < 2)
        {
            throw new ArgumentException("At least one column (two edges) is needed.", nameof(edges));
        }

        output.Clear();
        if (count == 0)
        {
            return;
        }

        var columns = edges.Length - 1;
        var end = start + count;
        var ascending = source.X(end - 1) >= source.X(start);
        var (lo, hi) = VisibleRange(source, start, count, edges[0], edges[^1]);

        // Few samples: all of them, with one neighbour on each side.
        var first = Math.Max(start, lo - 1);
        var last = Math.Min(end, hi + 1);
        if (hi - lo <= 4 * columns)
        {
            AddRaw(source, first, last, output);
            output.IsRaw = true;
            return;
        }

        if (first < lo)
        {
            AddRaw(source, first, lo, output);
        }

        // Column boundaries as sample indices, in sample order.
        Span<int> bounds = columns + 1 <= 4096 ? stackalloc int[columns + 1] : new int[columns + 1];
        for (var k = 0; k <= columns; k++)
        {
            bounds[k] = ascending
                ? (k == columns ? hi : LowerBound(source, lo, hi, edges[k]))
                : (k == 0 ? hi : FirstBelow(source, lo, hi, edges[k]));
        }

        for (var c = 0; c < columns; c++)
        {
            // Descending x: column c (in sample order) is the pixel column counted from the right.
            int a, b;
            if (ascending)
            {
                (a, b) = (bounds[c], bounds[c + 1]);
            }
            else
            {
                var k = columns - 1 - c;
                (a, b) = (k + 1 == columns ? lo : bounds[k + 1], bounds[k]);
            }

            AddColumn(pyramid, a, b, output);
        }

        if (hi < last)
        {
            AddRaw(source, hi, last, output);
        }
    }

    /// <summary>
    /// The samples <c>[lo, hi)</c> of the step <c>[start, start + count)</c> whose x lies in
    /// <c>[xMin, xMax]</c>. The scale must be monotonic within the step (rising or falling).
    /// </summary>
    public static (int Lo, int Hi) VisibleRange(TraceSamples source, int start, int count, double xMin, double xMax)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckRange(source, start, count);
        if (count == 0 || !(xMin <= xMax))
        {
            return (start, start);
        }

        var end = start + count;
        if (source.X(end - 1) >= source.X(start))
        {
            var lo = LowerBound(source, start, end, xMin);
            var hi = UpperBound(source, lo, end, xMax);
            return (lo, hi);
        }
        else
        {
            var lo = FirstAtOrBelow(source, start, end, xMax);
            var hi = FirstBelow(source, lo, end, xMin);
            return (lo, hi);
        }
    }

    private static void AddColumn(MinMaxPyramid pyramid, int a, int b, TracePoints output)
    {
        var source = pyramid.Source;
        var n = b - a;
        if (n <= 0)
        {
            return;
        }

        if (n <= 4)
        {
            AddRaw(source, a, b, output);
            return;
        }

        double x0 = source.X(a), x1 = source.X(b - 1);
        output.Add(x0, source.Y(a));
        var range = pyramid.Query(a, b);
        if (!range.IsEmpty)
        {
            var xc = (x0 + x1) / 2;
            output.Add(xc, range.Min);
            output.Add(xc, range.Max);
        }

        output.Add(x1, source.Y(b - 1));
    }

    private static void AddRaw(TraceSamples source, int a, int b, TracePoints output)
    {
        var n = b - a;
        if (n <= 0)
        {
            return;
        }

        output.Reserve(n);
        source.ReadX(a, output.FreeX(n));
        source.ReadY(a, output.FreeY(n));
        output.Commit(n);
    }

    // Binary searches over [lo, hi) of a rising or falling scale.
    internal static int LowerBound(TraceSamples s, int lo, int hi, double x) => Search(s, lo, hi, v => v >= x);

    internal static int UpperBound(TraceSamples s, int lo, int hi, double x) => Search(s, lo, hi, v => v > x);

    internal static int FirstBelow(TraceSamples s, int lo, int hi, double x) => Search(s, lo, hi, v => v < x);

    internal static int FirstAtOrBelow(TraceSamples s, int lo, int hi, double x) => Search(s, lo, hi, v => v <= x);

    /// <summary>The first index in [lo, hi) whose x satisfies <paramref name="past"/> (which must be monotonic), or hi.</summary>
    private static int Search(TraceSamples source, int lo, int hi, Func<double, bool> past)
    {
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (past(source.X(mid)))
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }

    private static void CheckRange(TraceSamples source, int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, source.Length - count, nameof(start));
    }
}
