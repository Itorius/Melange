using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;

namespace Melange.Schematic.Connectivity;

/// <summary>
/// Extracts nets from a document (docs/architecture/03-schematic-model.md, "Connectivity"):
/// union-find over connection points, where wires join their ends, a wire end, pin or label
/// on the inside of another wire joins it (a T-junction; plain crossings do not connect),
/// labels with the same name join, and ground symbols and labels or ports named <c>0</c>/<c>GND</c>
/// are node 0. Results are cached per snapshot; call <see cref="ClearCache"/> when the
/// resolver's definitions change.
/// </summary>
public sealed class NetExtractor(IPinResolver resolver)
{
    public const string UnknownComponentCode = "connectivity.unknown-component";
    public const string MultipleNamesCode = "connectivity.multiple-names";
    public const string NameClashCode = "connectivity.name-clash";

    private readonly ConditionalWeakTable<SchematicDocument, ConnectivityResult> _cache = new();

    /// <summary>Forgets cached results, for example after a library was loaded or changed.</summary>
    public void ClearCache() => _cache.Clear();

    public ConnectivityResult Extract(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return _cache.GetValue(document, Compute);
    }

    public static bool IsGroundName(string name) =>
        name == "0" || string.Equals(name, "GND", StringComparison.OrdinalIgnoreCase);

    private ConnectivityResult Compute(SchematicDocument document)
    {
        var points = new UnionFind();
        var diagnostics = new DiagnosticCollector();
        var groundRoot = points.Node(GroundKey);

        // Connection points of everything except wires, each with the key of its point.
        var pinPoints = new List<(PinRef Pin, PointKey Point)>();
        var anchors = new List<(SheetObject Item, PointKey Point)>();

        foreach (var sheet in document.Sheets)
        {
            var wires = sheet.Wires.ToList();
            foreach (var wire in wires)
            {
                points.Union(new PointKey(sheet.Id, wire.A), new PointKey(sheet.Id, wire.B));
            }

            var connectionPoints = new List<PointKey>();
            foreach (var component in sheet.Components)
            {
                var resolved = resolver.Resolve(component);
                if (resolved is null)
                {
                    diagnostics.Add(Diagnostic.Warning(UnknownComponentCode,
                        $"{component.Designator}: component '{component.Definition}' is not in any library, so its pins are not connected.").For(component.Id));
                    continue;
                }

                for (var index = 0; index < resolved.Pins.Count; index++)
                {
                    var key = new PointKey(sheet.Id, component.Position + component.Orientation.Apply(resolved.Pins[index].Offset));
                    pinPoints.Add((new PinRef(component.Id, index), key));
                    connectionPoints.Add(key);
                    if (resolved.IsGround)
                    {
                        points.Union(key, GroundKey);
                    }
                }
            }

            foreach (var item in sheet.Objects.Values)
            {
                GridPoint? anchor = item switch
                {
                    NetLabel label => label.Anchor,
                    Port port => port.Anchor,
                    _ => null,
                };
                if (anchor is { } p)
                {
                    var key = new PointKey(sheet.Id, p);
                    anchors.Add((item, key));
                    connectionPoints.Add(key);
                    points.Node(key);
                }
            }

            connectionPoints.AddRange(wires.SelectMany(w => new[] { new PointKey(sheet.Id, w.A), new PointKey(sheet.Id, w.B) }));

            // T-junctions: a connection point on the inside of a wire joins that wire.
            foreach (var point in connectionPoints.Distinct())
            {
                foreach (var wire in wires)
                {
                    if (wire.Segment.ContainsInInterior(point.Point))
                    {
                        points.Union(point, new PointKey(sheet.Id, wire.A));
                    }
                }
            }
        }

        // Labels with the same name join: local ones per sheet, global ones everywhere; 0 and GND are ground.
        foreach (var (item, point) in anchors)
        {
            switch (item)
            {
                case NetLabel label when IsGroundName(label.Name):
                    points.Union(point, GroundKey);
                    break;
                case Port port when IsGroundName(port.Name):
                    points.Union(point, GroundKey);
                    break;
                case NetLabel { Scope: LabelScope.Global } label:
                    points.Union(point, NameKey(ObjectId.Empty, label.Name));
                    break;
                case NetLabel label:
                    points.Union(point, NameKey(point.Sheet, label.Name));
                    break;
                case Port port:
                    points.Union(point, NameKey(point.Sheet, port.Name));
                    break;
            }
        }

        // Group everything by root.
        var groups = new Dictionary<int, Group>();
        Group GroupOf(PointKey key)
        {
            var root = points.Find(points.Node(key));
            if (!groups.TryGetValue(root, out var group))
            {
                groups[root] = group = new Group();
            }

            return group;
        }

        foreach (var sheet in document.Sheets)
        {
            foreach (var wire in sheet.Wires)
            {
                GroupOf(new PointKey(sheet.Id, wire.A)).Objects.Add(wire.Id);
            }
        }

        foreach (var (pin, point) in pinPoints)
        {
            GroupOf(point).Pins.Add(pin);
        }

        foreach (var (item, point) in anchors)
        {
            GroupOf(point).Anchors.Add(item);
        }

        var ground = groups.GetValueOrDefault(points.Find(groundRoot));
        var nets = new List<Net>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0" };
        var unnamed = new List<Group>();
        var named = new List<(Group Group, string Name, NetNameSource Source)>();

        foreach (var group in groups.Values.Where(g => g.Pins.Count > 0 || g.Objects.Count > 0 || g.Anchors.Count > 0))
        {
            if (ReferenceEquals(group, ground))
            {
                var shorted = group.Anchors
                    .Where(a => a is NetLabel l && !IsGroundName(l.Name) || a is Port p && !IsGroundName(p.Name))
                    .ToList();
                if (shorted.Count > 0)
                {
                    var names = shorted.Select(a => a is NetLabel l ? l.Name : ((Port)a).Name).Distinct(StringComparer.OrdinalIgnoreCase);
                    diagnostics.Add(Diagnostic.Warning(MultipleNamesCode, $"{string.Join(", ", names)} is connected to ground (node 0).")
                        .For([.. shorted.Select(a => a.Id)]));
                }

                nets.Add(group.ToNet("0", NetNameSource.Ground));
                continue;
            }

            if (NameOf(group, diagnostics) is { } name)
            {
                named.Add((group, name.Name, name.Source));
            }
            else
            {
                unnamed.Add(group);
            }
        }

        // Separate nets with the same name (local labels on two sheets, a local and a global label):
        // global labels keep the name first, then local labels, then ports, each in key order.
        foreach (var (group, baseName, source) in named.OrderBy(n => n.Source == NetNameSource.GlobalLabel ? 0 : (int)n.Source).ThenBy(n => n.Group.Key))
        {
            var name = baseName;
            for (var n = 2; !usedNames.Add(name); n++)
            {
                name = $"{baseName}_{n}";
            }

            if (name != baseName)
            {
                diagnostics.Add(Diagnostic.Warning(NameClashCode, $"Another net is already named {baseName}; this one is netlisted as {name}.")
                    .For([.. group.Anchors.Select(a => a.Id)]));
            }

            nets.Add(group.ToNet(name, source));
        }

        // Auto names in order of each net's oldest object, so adding something elsewhere keeps them.
        var counter = 0;
        foreach (var group in unnamed.OrderBy(g => g.Key))
        {
            string name;
            do
            {
                name = "N" + (++counter).ToString("000", CultureInfo.InvariantCulture);
            }
            while (!usedNames.Add(name));

            nets.Add(group.ToNet(name, NetNameSource.Auto));
        }

        var ordered = nets
            .OrderBy(n => n.IsGround ? 0 : 1)
            .ThenBy(n => n.NameSource == NetNameSource.Auto ? 1 : 0)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
        return new ConnectivityResult(ordered, [.. diagnostics]);
    }

    private static (string Name, NetNameSource Source)? NameOf(Group group, DiagnosticCollector diagnostics)
    {
        var candidates = group.Anchors
            .Select(a => a switch
            {
                NetLabel { Scope: LabelScope.Local } l => (l.Name, Source: NetNameSource.Label),
                Port p => (p.Name, Source: NetNameSource.Port),
                NetLabel l => (l.Name, Source: NetNameSource.GlobalLabel),
                _ => throw new InvalidOperationException(),
            })
            .OrderBy(c => c.Source)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var distinct = candidates.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count > 1)
        {
            diagnostics.Add(Diagnostic.Warning(MultipleNamesCode,
                $"Net {candidates[0].Name} is also named {string.Join(", ", distinct.Skip(1))}: these names are shorted together.")
                .For([.. group.Anchors.Select(a => a.Id)]));
        }

        return candidates[0];
    }

    private static readonly PointKey GroundKey = new(ObjectId.Empty, new GridPoint(int.MinValue, int.MinValue));

    // Names live outside the grid: one key per name and scope (ObjectId.Empty is the global scope).
    private static PointKey NameKey(ObjectId sheet, string name) => new(sheet, default, name.ToUpperInvariant());

    private readonly record struct PointKey(ObjectId Sheet, GridPoint Point, string? Name = null);

    private sealed class Group
    {
        public List<PinRef> Pins { get; } = [];

        public List<ObjectId> Objects { get; } = [];

        public List<SheetObject> Anchors { get; } = [];

        // Wires, labels and ports belong to one net each, so the oldest of them identifies it;
        // a net of pins only is identified by its first pin (a pin is on exactly one net).
        public NetKey Key =>
            Objects.Count > 0 || Anchors.Count > 0
                ? new NetKey(Objects.Concat(Anchors.Select(a => a.Id)).Min())
                : Pins.Select(p => new NetKey(p.Component, p.Index)).Min();

        public Net ToNet(string name, NetNameSource source) =>
            new(name, source,
                [.. Pins.Distinct().OrderBy(p => p.Component).ThenBy(p => p.Index)],
                [.. Objects.Concat(Anchors.Select(a => a.Id)).Distinct().Order()])
            { Key = Key };
    }

    private sealed class UnionFind
    {
        private readonly Dictionary<PointKey, int> _ids = [];
        private readonly List<int> _parent = [];

        public int Node(PointKey key)
        {
            if (!_ids.TryGetValue(key, out var id))
            {
                id = _parent.Count;
                _ids[key] = id;
                _parent.Add(id);
            }

            return id;
        }

        public int Find(int x)
        {
            while (_parent[x] != x)
            {
                _parent[x] = _parent[_parent[x]];
                x = _parent[x];
            }

            return x;
        }

        public void Union(PointKey a, PointKey b)
        {
            var ra = Find(Node(a));
            var rb = Find(Node(b));
            if (ra != rb)
            {
                _parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
            }
        }
    }
}
