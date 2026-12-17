namespace Melange.Results.Decimation;

/// <summary>
/// The points to draw for a trace, in sample order: x and y in data units. A NaN y is a gap.
/// Reused between frames to avoid allocating.
/// </summary>
public sealed class TracePoints
{
    private double[] _x = new double[256];
    private double[] _y = new double[256];

    public int Count { get; private set; }

    /// <summary>True when every visible sample is listed (zoomed in); false when decimated.</summary>
    public bool IsRaw { get; internal set; }

    public ReadOnlySpan<double> X => _x.AsSpan(0, Count);

    public ReadOnlySpan<double> Y => _y.AsSpan(0, Count);

    public void Clear()
    {
        Count = 0;
        IsRaw = false;
    }

    public void Add(double x, double y)
    {
        if (Count == _x.Length)
        {
            Array.Resize(ref _x, Count * 2);
            Array.Resize(ref _y, Count * 2);
        }

        _x[Count] = x;
        _y[Count] = y;
        Count++;
    }

    /// <summary>Room to append <paramref name="count"/> points directly (for bulk reads); fill <see cref="FreeX"/> and <see cref="FreeY"/>, then call <see cref="Commit"/>.</summary>
    internal void Reserve(int count)
    {
        var needed = Count + count;
        if (needed > _x.Length)
        {
            var size = Math.Max(needed, _x.Length * 2);
            Array.Resize(ref _x, size);
            Array.Resize(ref _y, size);
        }

    }

    internal Span<double> FreeX(int count) => _x.AsSpan(Count, count);

    internal Span<double> FreeY(int count) => _y.AsSpan(Count, count);

    internal void Commit(int count) => Count += count;
}
