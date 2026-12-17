namespace Melange.Core.Geometry;

/// <summary>
/// An axis-aligned rectangle on the grid. <see cref="Min"/> and <see cref="Max"/> are both
/// inside it (bounds are inclusive), so the bounds of a single point have zero width.
/// </summary>
public readonly record struct GridRect
{
    public GridRect(GridPoint a, GridPoint b)
    {
        Min = new GridPoint(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        Max = new GridPoint(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    public GridPoint Min { get; }

    public GridPoint Max { get; }

    public int Width => Max.X - Min.X;

    public int Height => Max.Y - Min.Y;

    public bool Contains(GridPoint p) => p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y;

    public bool Contains(GridRect other) => Contains(other.Min) && Contains(other.Max);

    /// <summary>True when the rectangles share at least one point, edges included.</summary>
    public bool Intersects(GridRect other) =>
        Min.X <= other.Max.X && other.Min.X <= Max.X && Min.Y <= other.Max.Y && other.Min.Y <= Max.Y;

    public GridRect Union(GridRect other) =>
        new(new GridPoint(Math.Min(Min.X, other.Min.X), Math.Min(Min.Y, other.Min.Y)),
            new GridPoint(Math.Max(Max.X, other.Max.X), Math.Max(Max.Y, other.Max.Y)));

    /// <summary>Grows the rectangle by <paramref name="amount"/> on every side; a negative amount shrinks it.</summary>
    public GridRect Inflate(int amount)
    {
        if (-amount * 2L > Math.Min(Width, Height))
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Shrinking by this much would turn the rectangle inside out.");
        }

        return new(new GridPoint(Min.X - amount, Min.Y - amount), new GridPoint(Max.X + amount, Max.Y + amount));
    }

    /// <summary>The bounds of a set of points, or null when there are none.</summary>
    public static GridRect? Bounds(IEnumerable<GridPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        GridRect? bounds = null;
        foreach (var p in points)
        {
            var single = new GridRect(p, p);
            bounds = bounds is { } b ? b.Union(single) : single;
        }

        return bounds;
    }

    public override string ToString() => $"[{Min} .. {Max}]";
}
