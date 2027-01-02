using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Spatial;

namespace Melange.Schematic.Editing;

/// <summary>
/// Finds a path of horizontal and vertical wires between two points, for callers that say what to connect but not where
/// the wires go, such as an agent. The path never touches a pin, label, port or wire end of another net and never bends on
/// another wire, so it connects nothing else; it may cross wires. It keeps clear of parts when it can, and prefers short
/// paths with few bends and crossings. It starts and ends anywhere on the wires already attached to the two points.
/// </summary>
public static class WireRouter
{
    private const int Step = SheetGeometry.SnapStep;
    private const int BendCost = 3 * Step;
    private const int CrossingCost = 2 * Step;
    private const int BodyCost = 60 * Step;

    /// <summary>How far around the two points a path is looked for, first close by and then further away.</summary>
    private static readonly int[] Margins = [10 * Step, 60 * Step];

    /// <summary>The wires to add, empty when the points are joined already; null when there is no way through.</summary>
    /// <param name="sheet">The sheet.</param>
    /// <param name="from">A point on the first net, such as a pin.</param>
    /// <param name="to">A point on the second net.</param>
    /// <param name="pins">Finds the pins of parts.</param>
    /// <param name="bodyOf">The area a part covers on the sheet; null when it is not known.</param>
    public static IReadOnlyList<GridSegment>? Route(Sheet sheet, GridPoint from, GridPoint to, IPinResolver pins, Func<ComponentInstance, GridRect?>? bodyOf = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(pins);

        var wires = sheet.Wires.Select(w => w.Segment).Where(s => !s.IsPoint).ToList();
        var points = sheet.Components.SelectMany(c => PinsOf(c, pins))
            .Concat(sheet.Labels.Select(l => l.Anchor))
            .Concat(sheet.Ports.Select(p => p.Anchor))
            .Concat(sheet.Taps.SelectMany(t => new[] { t.BusEnd, t.NetEnd }))
            .Concat(wires.SelectMany(w => new[] { w.A, w.B }))
            .ToHashSet();
        var start = Joined(from, wires);
        if (start.Has(to))
        {
            return [];
        }

        var goal = Joined(to, wires);
        var others = wires.Where(w => !start.Wires.Contains(w) && !goal.Wires.Contains(w)).ToList();
        var blocked = points.Where(p => !start.Has(p) && !goal.Has(p)).ToList();
        var bodies = bodyOf is null ? [] : sheet.Components.Select(bodyOf).OfType<GridRect>().ToList();
        foreach (var margin in Margins)
        {
            var area = new GridRect(from, to).Inflate(margin);
            if (new Lattice(area, start, goal, others, blocked, bodies).Search() is { } path)
            {
                return path;
            }
        }

        return null;
    }

    private static IEnumerable<GridPoint> PinsOf(ComponentInstance component, IPinResolver pins) =>
        pins.Resolve(component)?.Pins.Select(p => component.Position + component.Orientation.Apply(p.Offset)) ?? [];

    /// <summary>The wires attached to a point, directly or through each other. Where wires only cross they are not attached.</summary>
    private static Cluster Joined(GridPoint point, List<GridSegment> wires)
    {
        var attached = new HashSet<GridSegment>();
        var open = new Queue<GridPoint>([point]);
        var ends = new HashSet<GridPoint> { point };
        while (open.TryDequeue(out var at))
        {
            foreach (var wire in wires.Where(w => !attached.Contains(w) && w.Contains(at)).ToList())
            {
                attached.Add(wire);

                // Its ends, and the ends of other wires that sit on it.
                foreach (var end in wires.SelectMany(w => new[] { w.A, w.B }).Where(wire.Contains))
                {
                    if (ends.Add(end))
                    {
                        open.Enqueue(end);
                    }
                }
            }
        }

        return new Cluster(point, attached);
    }

    private sealed record Cluster(GridPoint Point, HashSet<GridSegment> Wires)
    {
        public bool Has(GridPoint p) => p == Point || Wires.Any(w => w.Contains(p));
    }

    /// <summary>
    /// The places a wire can go: every coordinate at which something is, and one step beside it. Everything that a wire could
    /// touch is at a crossing of these lines, so only the crossings have to be checked.
    /// </summary>
    private sealed class Lattice
    {
        private readonly int[] _x;
        private readonly int[] _y;
        private readonly bool[] _isStart;
        private readonly bool[] _isGoal;
        private readonly bool[] _isBlocked;
        private readonly bool[] _isOnWire;
        private readonly bool[] _rightInBody;
        private readonly bool[] _downInBody;

        public Lattice(GridRect area, Cluster start, Cluster goal, List<GridSegment> others, List<GridPoint> blocked, List<GridRect> bodies)
        {
            blocked = [.. blocked.Where(area.Contains)];
            others = [.. others.Where(w => area.Intersects(w.Bounds))];
            bodies = [.. bodies.Where(area.Intersects)];
            var near = blocked.Append(start.Point).Append(goal.Point)
                .Concat(start.Wires.Concat(goal.Wires).SelectMany(w => new[] { w.A, w.B })).ToList();
            var middle = Snap(new GridPoint((start.Point.X + goal.Point.X) / 2, (start.Point.Y + goal.Point.Y) / 2));
            _x = Lines(near.Select(p => p.X), bodies.Select(b => (b.Min.X, b.Max.X)), middle.X, area.Min.X, area.Max.X);
            _y = Lines(near.Select(p => p.Y), bodies.Select(b => (b.Min.Y, b.Max.Y)), middle.Y, area.Min.Y, area.Max.Y);

            var count = _x.Length * _y.Length;
            (_isStart, _isGoal, _isBlocked, _isOnWire) = (new bool[count], new bool[count], new bool[count], new bool[count]);
            (_rightInBody, _downInBody) = (new bool[count], new bool[count]);
            foreach (var point in blocked)
            {
                Mark(_isBlocked, new GridSegment(point, point));
            }

            others.ForEach(w => Mark(_isOnWire, w));
            Mark(_isStart, new GridSegment(start.Point, start.Point));
            Mark(_isGoal, new GridSegment(goal.Point, goal.Point));
            foreach (var wire in start.Wires)
            {
                Mark(_isStart, wire);
            }

            foreach (var wire in goal.Wires)
            {
                Mark(_isGoal, wire);
            }

            foreach (var body in bodies)
            {
                for (var j = First(_y, body.Min.Y); j < _y.Length && _y[j] <= body.Max.Y; j++)
                {
                    for (var i = First(_x, body.Min.X); i < _x.Length && _x[i] <= body.Max.X; i++)
                    {
                        // Along the edge of the body is still clear of it.
                        _rightInBody[Index(i, j)] |= _x[i] < body.Max.X && _y[j] > body.Min.Y && _y[j] < body.Max.Y;
                        _downInBody[Index(i, j)] |= _y[j] < body.Max.Y && _x[i] > body.Min.X && _x[i] < body.Max.X;
                    }
                }
            }
        }

        /// <summary>The cheapest path, by Dijkstra's algorithm over places and the direction one arrives in.</summary>
        public IReadOnlyList<GridSegment>? Search()
        {
            var states = _x.Length * _y.Length * 2; // even: arrived along x, odd: along y
            var cost = new int[states];
            var previous = new int[states];
            Array.Fill(cost, int.MaxValue);
            Array.Fill(previous, -1);
            var open = new PriorityQueue<int, int>();
            for (var node = 0; node < _isStart.Length; node++)
            {
                if (_isStart[node] && CanEnd(node))
                {
                    cost[node * 2] = cost[(node * 2) + 1] = 0;
                    open.Enqueue(node * 2, 0);
                    open.Enqueue((node * 2) + 1, 0);
                }
            }

            while (open.TryDequeue(out var state, out var at))
            {
                if (at > cost[state])
                {
                    continue;
                }

                var node = state / 2;
                if (_isGoal[node] && CanEnd(node))
                {
                    return Path(state, previous);
                }

                var (i, j) = (node % _x.Length, node / _x.Length);
                var vertical = state % 2 == 1;
                Try(i + 1, j, false, node, _rightInBody);
                Try(i - 1, j, false, node - 1, _rightInBody);
                Try(i, j + 1, true, node, _downInBody);
                Try(i, j - 1, true, node - _x.Length, _downInBody);

                void Try(int toI, int toJ, bool alongY, int edge, bool[] inBody)
                {
                    if (toI < 0 || toJ < 0 || toI >= _x.Length || toJ >= _y.Length)
                    {
                        return;
                    }

                    var to = Index(toI, toJ);
                    var turns = alongY != vertical && previous[state] >= 0;
                    if (_isBlocked[to] || (turns && !CanEnd(node)))
                    {
                        return;
                    }

                    var next = at + Math.Abs(_x[toI] - _x[i]) + Math.Abs(_y[toJ] - _y[j])
                        + (turns ? BendCost : 0) + (_isOnWire[to] ? CrossingCost : 0) + (inBody[edge] ? BodyCost : 0);
                    var target = (to * 2) + (alongY ? 1 : 0);
                    if (next < cost[target])
                    {
                        cost[target] = next;
                        previous[target] = state;
                        open.Enqueue(target, next);
                    }
                }
            }

            return null;
        }

        /// <summary>Whether a wire can end or bend here: on another net's wire that would connect the two.</summary>
        private bool CanEnd(int node) => !_isBlocked[node] && !_isOnWire[node];

        private List<GridSegment> Path(int state, int[] previous)
        {
            var points = new List<GridPoint>();
            for (var s = state; s >= 0; s = previous[s])
            {
                var p = new GridPoint(_x[s / 2 % _x.Length], _y[s / 2 / _x.Length]);
                if (points.Count >= 2 && (points[^2].X == p.X && points[^1].X == p.X || points[^2].Y == p.Y && points[^1].Y == p.Y))
                {
                    points[^1] = p;
                }
                else
                {
                    points.Add(p);
                }
            }

            points.Reverse();
            return [.. points.Zip(points.Skip(1), (a, b) => new GridSegment(a, b))];
        }

        private int Index(int i, int j) => (j * _x.Length) + i;

        private void Mark(bool[] map, GridSegment segment)
        {
            var bounds = segment.Bounds;
            for (var j = First(_y, bounds.Min.Y); j < _y.Length && _y[j] <= bounds.Max.Y; j++)
            {
                for (var i = First(_x, bounds.Min.X); i < _x.Length && _x[i] <= bounds.Max.X; i++)
                {
                    var p = new GridPoint(_x[i], _y[j]);
                    if (segment.IsPoint ? p == segment.A : segment.Contains(p))
                    {
                        map[Index(i, j)] = true;
                    }
                }
            }
        }

        private static int First(int[] lines, int from)
        {
            var at = Array.BinarySearch(lines, from);
            return at < 0 ? ~at : at;
        }

        private static int[] Lines(IEnumerable<int> points, IEnumerable<(int Min, int Max)> bodies, int middle, int min, int max) =>
        [
            .. points.SelectMany(p => new[] { p - Step, p, p + Step })
                .Concat(bodies.SelectMany(b => new[] { SnapDown(b.Min) - Step, SnapDown(b.Min), SnapUp(b.Max), SnapUp(b.Max) + Step }))
                .Append(middle)
                .Where(v => v >= min && v <= max)
                .Distinct()
                .Order(),
        ];

        private static GridPoint Snap(GridPoint p) => new(SnapDown(p.X), SnapDown(p.Y));

        private static int SnapDown(int value) => (int)Math.Floor(value / (double)Step) * Step;

        private static int SnapUp(int value) => (int)Math.Ceiling(value / (double)Step) * Step;
    }
}
