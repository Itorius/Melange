using Melange.Core.Geometry;

namespace Melange.Schematic.Connectivity;

/// <summary>
/// Where the canvas draws connection marks on one sheet (docs/architecture/03-schematic-model.md):
/// junction dots where three or more wire ends and pins meet or a wire end lands on another
/// wire's inside, and small markers on dangling wire ends and unconnected pins. They are computed
/// from geometry, never stored. Crossing wires do not connect, so a crossing gets no dot.
/// </summary>
public sealed record SheetMarkers(IReadOnlyList<GridPoint> Junctions, IReadOnlyList<GridPoint> DanglingEnds, IReadOnlyList<GridPoint> UnconnectedPins)
{
    public static SheetMarkers Empty { get; } = new([], [], []);

    public static SheetMarkers Compute(Sheet sheet, IPinResolver pins)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(pins);

        var wires = sheet.Wires.Where(w => w.A != w.B).ToList();

        // How many wire ends and pins sit on each point.
        var ends = new Dictionary<GridPoint, int>();
        void Count(GridPoint p) => ends[p] = ends.GetValueOrDefault(p) + 1;
        foreach (var wire in wires)
        {
            Count(wire.A);
            Count(wire.B);
        }

        var pinPoints = new List<GridPoint>();
        foreach (var component in sheet.Components)
        {
            if (pins.Resolve(component) is not { } resolved)
            {
                continue;
            }

            // A pin that is a bus is in the list once for each net.
            foreach (var pin in resolved.Pins.Where(p => p.Bus is null or { Place: 0 }))
            {
                var point = component.Orientation.Apply(pin.Offset) + component.Position;
                pinPoints.Add(point);
                Count(point);
            }
        }

        var anchors = sheet.Labels.Select(l => l.Anchor).Concat(sheet.Ports.Select(p => p.Anchor)).Concat(sheet.Taps.SelectMany(t => new[] { t.BusEnd, t.NetEnd })).ToHashSet();

        // Points that lie inside some wire: a T-junction there.
        var onWire = new HashSet<GridPoint>();
        foreach (var point in ends.Keys.Concat(anchors))
        {
            if (wires.Any(w => w.Segment.ContainsInInterior(point)))
            {
                onWire.Add(point);
            }
        }

        var junctions = ends
            .Where(e => e.Value >= 3 || (onWire.Contains(e.Key) && e.Value >= 1))
            .Select(e => e.Key)
            .Order(PointOrder.Instance)
            .ToList();

        var dangling = new List<GridPoint>();
        foreach (var wire in wires)
        {
            foreach (var end in new[] { wire.A, wire.B })
            {
                if (ends[end] == 1 && !onWire.Contains(end) && !anchors.Contains(end))
                {
                    dangling.Add(end);
                }
            }
        }

        var unconnected = pinPoints
            .Where(p => ends[p] == 1 && !onWire.Contains(p) && !anchors.Contains(p))
            .Order(PointOrder.Instance)
            .ToList();

        return new SheetMarkers(junctions, [.. dangling.Distinct().Order(PointOrder.Instance)], unconnected);
    }

    private sealed class PointOrder : IComparer<GridPoint>
    {
        public static PointOrder Instance { get; } = new();

        public int Compare(GridPoint a, GridPoint b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X);
    }
}
