using Melange.Core.Geometry;

namespace Melange.Schematic.Spatial;

/// <summary>Drawing layers, bottom to top. Hit testing prefers objects on higher layers.</summary>
public enum ObjectLayer
{
    Wire,
    Component,

    /// <summary>Labels, ports, text and directives.</summary>
    Annotation,
}

/// <summary>
/// Where an object is, for hit testing and culling: its bounds, its layer, and for a wire the
/// segment itself, so a click beside a diagonal wire does not hit it. For a label or text it is the anchor and
/// where the words are: near the anchor or on the words hits it, but not the wire that runs just below them.
/// </summary>
public readonly record struct ObjectShape(GridRect Bounds, ObjectLayer Layer, GridSegment? Segment = null, GridPoint? Anchor = null, GridRect? Words = null)
{
    /// <summary>True when <paramref name="point"/> is within <paramref name="tolerance"/> of the shape.</summary>
    public bool Hits(GridPoint point, int tolerance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        if (Words is { } words && Anchor is { } anchor)
        {
            return words.Contains(point) || new GridRect(anchor, anchor).Inflate(tolerance).Contains(point);
        }

        if (Segment is not { } segment)
        {
            return Bounds.Inflate(tolerance).Contains(point);
        }

        return SpatialMath.DistanceSquared(segment, point) <= (double)tolerance * tolerance;
    }

    /// <summary>True when the shape shares a point with <paramref name="rect"/>.</summary>
    public bool Touches(GridRect rect) =>
        Segment is { } segment ? SpatialMath.Intersects(segment, rect) : Bounds.Intersects(rect);
}

/// <summary>
/// Gives the shape of sheet objects. The schematic model does not know symbol graphics or text
/// sizes; the editor supplies them, the same way <see cref="Connectivity.IPinResolver"/> supplies pins.
/// </summary>
public interface IObjectGeometry
{
    ObjectShape ShapeOf(SheetObject item);
}

/// <summary>
/// Default shapes: wires are their segment; components use <paramref name="componentBounds"/>
/// (typically the symbol's bounds at the instance's position and orientation) or, when that
/// gives null, one snap step around their origin; labels, text and directives are their anchor, which hit
/// testing widens by its tolerance, and the words <paramref name="wordBounds"/> gives for them.
/// </summary>
public sealed class SheetGeometry(Func<ComponentInstance, GridRect?>? componentBounds = null, Func<SheetObject, GridRect?>? wordBounds = null) : IObjectGeometry
{
    /// <summary>One snap step in base units.</summary>
    public const int SnapStep = 16;

    public ObjectShape ShapeOf(SheetObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item switch
        {
            Wire wire => new ObjectShape(wire.Segment.Bounds, ObjectLayer.Wire, wire.Segment),
            ComponentInstance component => new ObjectShape(
                componentBounds?.Invoke(component) ?? new GridRect(component.Position, component.Position).Inflate(SnapStep),
                ObjectLayer.Component),
            NetLabel label => WordsAt(label, label.Anchor),
            // The outline next to the anchor counts, so a port can be picked by it.
            Port port => new ObjectShape(
                new GridRect(port.Anchor + new GridPoint(0, -SnapStep / 2), port.Anchor + new GridPoint(port.Direction == PortDirection.Output ? 24 : -24, SnapStep / 2)),
                ObjectLayer.Annotation),
            BusTap tap => new ObjectShape(tap.Segment.Bounds, ObjectLayer.Annotation, tap.Segment),
            TextItem text => WordsAt(text, text.Anchor),
            Directive directive => WordsAt(directive, directive.Anchor),
            _ => throw new NotSupportedException($"No shape for {item.GetType().Name}."),
        };
    }

    private ObjectShape WordsAt(SheetObject item, GridPoint anchor)
    {
        var point = new GridRect(anchor, anchor);
        return wordBounds?.Invoke(item) is { } words
            ? new ObjectShape(point.Union(words), ObjectLayer.Annotation, Anchor: anchor, Words: words)
            : new ObjectShape(point, ObjectLayer.Annotation);
    }
}

internal static class SpatialMath
{
    public static double DistanceSquared(GridSegment segment, GridPoint p)
    {
        double ax = segment.A.X, ay = segment.A.Y, bx = segment.B.X, by = segment.B.Y;
        double dx = bx - ax, dy = by - ay;
        var lengthSquared = (dx * dx) + (dy * dy);
        var t = lengthSquared == 0 ? 0 : Math.Clamp((((p.X - ax) * dx) + ((p.Y - ay) * dy)) / lengthSquared, 0, 1);
        double ex = ax + (t * dx) - p.X, ey = ay + (t * dy) - p.Y;
        return (ex * ex) + (ey * ey);
    }

    /// <summary>True when the segment shares a point with the rectangle (edges included).</summary>
    public static bool Intersects(GridSegment segment, GridRect rect)
    {
        if (!segment.Bounds.Intersects(rect))
        {
            return false;
        }

        if (rect.Contains(segment.A) || rect.Contains(segment.B) || segment.IsHorizontal || segment.IsVertical)
        {
            // An axis-aligned segment whose bounds overlap the rectangle crosses it.
            return true;
        }

        GridPoint c1 = rect.Min, c2 = new(rect.Max.X, rect.Min.Y), c3 = rect.Max, c4 = new(rect.Min.X, rect.Max.Y);
        return Crosses(segment, new GridSegment(c1, c2)) || Crosses(segment, new GridSegment(c2, c3)) ||
               Crosses(segment, new GridSegment(c3, c4)) || Crosses(segment, new GridSegment(c4, c1));
    }

    private static bool Crosses(GridSegment s, GridSegment t)
    {
        var d1 = Cross(t.A, t.B, s.A);
        var d2 = Cross(t.A, t.B, s.B);
        var d3 = Cross(s.A, s.B, t.A);
        var d4 = Cross(s.A, s.B, t.B);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
        {
            return true;
        }

        return (d1 == 0 && t.Contains(s.A)) || (d2 == 0 && t.Contains(s.B)) || (d3 == 0 && s.Contains(t.A)) || (d4 == 0 && s.Contains(t.B));
    }

    // The sign of the cross product (b - a) x (p - a); Int128 because the product needs 66 bits.
    private static int Cross(GridPoint a, GridPoint b, GridPoint p) =>
        Int128.Sign(((Int128)((long)b.X - a.X) * ((long)p.Y - a.Y)) - ((Int128)((long)b.Y - a.Y) * ((long)p.X - a.X)));
}
