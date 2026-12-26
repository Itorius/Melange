using System.Buffers;

namespace Melange.Results.Decimation;

/// <summary>The smallest and largest value of a range; empty when it held no numbers.</summary>
public readonly record struct MinMax(double Min, double Max)
{
    public static MinMax Empty { get; } = new(double.PositiveInfinity, double.NegativeInfinity);

    public bool IsEmpty => Min > Max;

    public MinMax Include(double value) =>
        double.IsNaN(value) ? this : new MinMax(Math.Min(Min, value), Math.Max(Max, value));

    public MinMax Include(MinMax other) => new(Math.Min(Min, other.Min), Math.Max(Max, other.Max));
}

/// <summary>
/// Min/max of a trace's values over blocks of <see cref="BlockSize"/> samples, and over 2, 4, 8, ...
/// such blocks above that (docs/architecture/06-results.md). Answers the min/max of any index range
/// in O(log n) instead of reading every sample. NaN values are ignored.
/// </summary>
public sealed class MinMaxPyramid
{
    /// <summary>Samples per block of the finest level. Ranges shorter than a block are read directly.</summary>
    public const int BlockSize = 32;

    private const int ChunkSize = 1 << 16;

    private readonly TraceSamples _source;
    private readonly MinMax[][] _levels;

    private MinMaxPyramid(TraceSamples source, MinMax[][] levels)
    {
        _source = source;
        _levels = levels;
    }

    public TraceSamples Source => _source;

    /// <summary>Memory used by the pyramid, in bytes.</summary>
    public long SizeInBytes => _levels.Sum(l => (long)l.Length) * 16;

    /// <summary>Reads the whole trace once. Large traces take a while: build them off the UI thread.</summary>
    public static MinMaxPyramid Build(TraceSamples source, CancellationToken cancellationToken = default) => Build(source, null, 0, cancellationToken);

    /// <summary>Builds the pyramid of a trace that got other points at its end, from the one it had.</summary>
    /// <param name="source">The trace.</param>
    /// <param name="earlier">The pyramid of the same trace before (during a run): only what came after is read.</param>
    /// <param name="same">
    /// How many of its first points are the same. The last of them may have changed, as a derivative does when the next
    /// point is another one.
    /// </param>
    /// <param name="cancellationToken">Stops reading.</param>
    public static MinMaxPyramid Build(TraceSamples source, MinMaxPyramid? earlier, int same, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var blocks = new MinMax[(source.Length + BlockSize - 1) / BlockSize];
        var known = earlier is null ? 0 : Math.Max(0, Math.Min(same, Math.Min(earlier.Source.Length, source.Length)) - 1) / BlockSize;
        if (known > 0)
        {
            Array.Copy(earlier!._levels[0], blocks, known);
        }

        var buffer = ArrayPool<double>.Shared.Rent(ChunkSize);
        try
        {
            for (var start = known * BlockSize; start < source.Length; start += ChunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var values = buffer.AsSpan(0, Math.Min(ChunkSize, source.Length - start));
                source.ReadY(start, values);
                for (var offset = 0; offset < values.Length; offset += BlockSize)
                {
                    blocks[(start + offset) / BlockSize] = Range(values.Slice(offset, Math.Min(BlockSize, values.Length - offset)));
                }
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(buffer);
        }

        var levels = new List<MinMax[]> { blocks };
        while (levels[^1].Length > 1)
        {
            var below = levels[^1];
            var level = new MinMax[(below.Length + 1) / 2];
            for (var i = 0; i < level.Length; i++)
            {
                level[i] = 2 * i + 1 < below.Length ? below[2 * i].Include(below[(2 * i) + 1]) : below[2 * i];
            }

            levels.Add(level);
        }

        return new MinMaxPyramid(source, [.. levels]);
    }

    /// <summary>The min/max of the samples in <c>[start, end)</c>.</summary>
    public MinMax Query(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, _source.Length);
        if (end <= start)
        {
            return MinMax.Empty;
        }

        // Whole blocks [lo, hi); the partial blocks at either end are read directly.
        var lo = (start + BlockSize - 1) / BlockSize;
        var hi = end / BlockSize;
        if (lo >= hi)
        {
            return ReadRange(start, end);
        }

        var result = ReadRange(start, lo * BlockSize).Include(ReadRange(hi * BlockSize, end));

        // Bottom-up over the levels, like a segment tree: take the odd nodes at either end, halve.
        for (var level = 0; lo < hi; level++, lo /= 2, hi /= 2)
        {
            var nodes = _levels[level];
            if ((lo & 1) == 1)
            {
                result = result.Include(nodes[lo++]);
            }

            if ((hi & 1) == 1)
            {
                result = result.Include(nodes[--hi]);
            }
        }

        return result;
    }

    private MinMax ReadRange(int start, int end)
    {
        if (end <= start)
        {
            return MinMax.Empty;
        }

        // Never more than two partial blocks.
        Span<double> values = stackalloc double[2 * BlockSize];
        values = values[..(end - start)];
        _source.ReadY(start, values);
        return Range(values);
    }

    private static MinMax Range(ReadOnlySpan<double> values)
    {
        var result = MinMax.Empty;
        foreach (var value in values)
        {
            result = result.Include(value);
        }

        return result;
    }
}
