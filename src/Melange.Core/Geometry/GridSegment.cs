namespace Melange.Core.Geometry;

/// <summary>
/// A straight segment between two grid points, such as a wire. It may run at any angle;
/// containment tests are exact because they use integer arithmetic only.
/// </summary>
public readonly record struct GridSegment(GridPoint A, GridPoint B)
{
    public bool IsPoint => A == B;

    public bool IsHorizontal => A.Y == B.Y && A.X != B.X;

    public bool IsVertical => A.X == B.X && A.Y != B.Y;

    public GridRect Bounds => new(A, B);

    public bool HasEndpoint(GridPoint p) => p == A || p == B;

    /// <summary>True when <paramref name="p"/> lies on the segment, endpoints included.</summary>
    public bool Contains(GridPoint p)
    {
        if (!Bounds.Contains(p))
        {
            return false;
        }

        // Collinear when the cross product of (B - A) and (p - A) is zero; long avoids overflow.
        var cross = ((long)(B.X - A.X) * (p.Y - A.Y)) - ((long)(B.Y - A.Y) * (p.X - A.X));
        return cross == 0;
    }

    /// <summary>
    /// True when <paramref name="p"/> lies on the segment but is not one of its endpoints,
    /// which is how a wire end landing on another wire forms a T-junction.
    /// </summary>
    public bool ContainsInInterior(GridPoint p) => !HasEndpoint(p) && Contains(p);

    public GridSegment Transform(Orientation orientation, GridPoint origin) =>
        new(orientation.Apply(A) + origin, orientation.Apply(B) + origin);

    public override string ToString() => $"{A} -> {B}";
}
