namespace Melange.Core.Geometry;

/// <summary>
/// A point on the schematic grid, in integer base units (1 base unit = 1/16 of the default
/// snap grid). Integer coordinates make connectivity exact: two pins connect when their
/// points are equal. The y axis points down, as on screen.
/// </summary>
public readonly record struct GridPoint(int X, int Y)
{
    public static GridPoint Origin => default;

    public static GridPoint operator +(GridPoint a, GridPoint b) => new(a.X + b.X, a.Y + b.Y);

    public static GridPoint operator -(GridPoint a, GridPoint b) => new(a.X - b.X, a.Y - b.Y);

    public static GridPoint operator -(GridPoint p) => new(-p.X, -p.Y);

    public override string ToString() => $"({X}, {Y})";
}
