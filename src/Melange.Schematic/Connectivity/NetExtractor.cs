using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Schematic.Hierarchy;

namespace Melange.Schematic.Connectivity;

/// <summary>
/// Extracts nets from a document (docs/architecture/03-schematic-model.md, "Connectivity"):
/// union-find over connection points, where wires join their ends, a wire end, pin or label
/// on the inside of another wire joins it (a T-junction; plain crossings do not connect),
/// labels with the same name join, and ground symbols and labels or ports named <c>0</c>/<c>GND</c>
/// are node 0. A wire that is a bus (<see cref="SheetBuses"/>) stands for several nets, and what is on it is joined to them
/// one by one in the order of their names; taps join single wires to them. A jumper joins the nets of its two pins, and the name at its second pin is the one that counts. Names are unique per netlist scope: each sheet used as a block has its own, the
/// other sheets share one, and global names are unique everywhere. Results are cached per snapshot; call <see cref="ClearCache"/> when the
/// resolver's definitions change.
/// </summary>
public sealed class NetExtractor(IPinResolver resolver)
{
    public const string UnknownComponentCode = "connectivity.unknown-component";
    public const string MultipleNamesCode = "connectivity.multiple-names";
    public const string NameClashCode = "connectivity.name-clash";

    /// <summary>What is on a bus has another number of nets, or is a single net.</summary>
    public const string BusWidthCode = "connectivity.bus-width";

    /// <summary>A tap that is not on a bus, or asks for a net the bus does not have.</summary>
    public const string BusTapCode = "connectivity.bus-tap";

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
        var hierarchy = SheetHierarchy.Of(document);
        var groundRoot = points.Node(GroundKey);

        // Connection points of everything except wires, each with the key of its point.
        var pinPoints = new List<PinPoint>();
        var marks = new List<(SheetObject Item, string Name, PointKey Point)>();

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
                    pinPoints.Add(new PinPoint(component, index, resolved, key));
                    connectionPoints.Add(key);
                    points.Node(key);
                }
            }

            foreach (var item in sheet.Objects.Values)
            {
                (string Name, GridPoint At)? anchor = item switch
                {
                    NetLabel label => (label.Name, label.Anchor),
                    Port port => (port.Name, port.Anchor),
                    _ => null,
                };
                if (anchor is { } mark)
                {
                    var key = new PointKey(sheet.Id, mark.At);
                    marks.Add((item, mark.Name, key));
                    connectionPoints.Add(key);
                    points.Node(key);
                }
                else if (item is BusTap tap)
                {
                    foreach (var end in new[] { tap.BusEnd, tap.NetEnd })
                    {
                        connectionPoints.Add(new PointKey(sheet.Id, end));
                        points.Node(connectionPoints[^1]);
                    }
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

        // Up to here points are joined that touch. A group of them that is a bus takes no part from here on: each of its
        // nets has a key of its own instead, which is joined to others.
        var buses = new Dictionary<int, BusSource>();
        foreach (var sheet in document.Sheets)
        {
            foreach (var source in SheetBuses.Sources(sheet, resolver).OrderBy(x => x.Rank).ThenBy(x => x.Id))
            {
                buses.TryAdd(points.Find(points.Node(new PointKey(sheet.Id, source.At))), source);
            }
        }

        var busObjects = new Dictionary<ObjectId, (BusSource Bus, ImmutableArray<PointKey> Nets)>();
        BusSource? BusAt(PointKey point) => buses.Count > 0 && buses.TryGetValue(points.Find(points.Node(point)), out var bus) ? bus : null;
        ImmutableArray<PointKey> NetsAt(PointKey point, BusSource bus)
        {
            var root = points.Find(points.Node(point));
            return [.. Enumerable.Range(0, bus.Name.Width).Select(place => new PointKey(point.Sheet, default, $"\nbus {root}", place))];
        }

        var pinNets = new List<(PinRef Pin, PointKey Point)>(pinPoints.Count);
        foreach (var pin in pinPoints)
        {
            var point = pin.Point;
            if (BusAt(point) is { } bus)
            {
                var (bit, name) = (pin.Resolved.Pins[pin.Index].Bus, pin.Resolved.Pins[pin.Index].Name);
                if (bit is { } own && own.Name.Width == bus.Name.Width)
                {
                    point = NetsAt(point, bus)[own.Place];
                }
                else
                {
                    // Left alone, so that it is not joined to whatever net happens to have its place.
                    point = new PointKey(point.Sheet, default, $"\npin {pin.Component.Id}", pin.Index);
                    if (bit is null or { Place: 0 })
                    {
                        diagnostics.Add(Diagnostic.Error(BusWidthCode, bit is { } other
                            ? $"Pin {other.Name} of {pin.Component.Designator} has {NetCount(other.Name.Width)}, but {TitleOf(bus)} there has {bus.Name.Width}."
                            : $"Pin {name} of {pin.Component.Designator} is a single net, but {TitleOf(bus)} is on it, which has {NetCount(bus.Name.Width)}. Take one off with a bus tap.")
                            .For(pin.Component.Id));
                    }
                }
            }

            pinNets.Add((new PinRef(pin.Component.Id, pin.Index), point));
            if (pin.Resolved.IsGround)
            {
                points.Union(point, GroundKey);
            }
        }

        var anchors = new List<(Anchor Anchor, PointKey Point)>(marks.Count);
        foreach (var (item, name, point) in marks)
        {
            var source = item switch
            {
                NetLabel { Scope: LabelScope.Global } => NetNameSource.GlobalLabel,
                NetLabel => NetNameSource.Label,
                _ => NetNameSource.Port,
            };
            if (BusName.IsTooWide(name))
            {
                diagnostics.Add(Diagnostic.Warning(BusWidthCode, $"{name} is an ordinary net: a bus can have up to {BusName.MaxWidth} nets.").For(item.Id));
            }

            if (BusAt(point) is not { } bus)
            {
                anchors.Add((new Anchor(item, name, name, source), point));
                continue;
            }

            var own = BusName.TryParse(name, out var parsed) ? parsed : (BusName?)null;
            if (own?.Width == bus.Name.Width)
            {
                busObjects[item.Id] = (bus, NetsAt(point, bus));
                anchors.AddRange(own.Value.Nets.Zip(bus.Name.Numbers, NetsAt(point, bus)).Select(n => (new Anchor(item, n.First, name, source, n.Second), n.Third)));
                continue;
            }

            // It still names the nets it would, only not those of this wire.
            diagnostics.Add(Diagnostic.Error(BusWidthCode, own is { } wrong
                ? $"{name} has {NetCount(wrong.Width)}, but its wire is {TitleOf(bus)}, which has {bus.Name.Width}."
                : $"{name} is a single net, but its wire is {TitleOf(bus)}, which has {NetCount(bus.Name.Width)}. Take one off with a bus tap.").For(item.Id));
            PointKey Apart(int place) => new(point.Sheet, default, $"\nlabel {item.Id}", place);
            if (own is { } whole)
            {
                busObjects[item.Id] = (new BusSource(point.Point, whole, 0, item.Id), [.. Enumerable.Range(0, whole.Width).Select(Apart)]);
                anchors.AddRange(whole.Nets.Zip(whole.Numbers).Select((n, place) => (new Anchor(item, n.First, name, source, n.Second), Apart(place))));
            }
            else
            {
                anchors.Add((new Anchor(item, name, name, source), Apart(0)));
            }
        }

        foreach (var (anchor, point) in anchors)
        {
            // Labels with the same name join: local ones per sheet, global ones everywhere; 0 and GND are ground.
            points.Union(point, IsGroundName(anchor.Name) ? GroundKey : NameKey(anchor.Source == NetNameSource.GlobalLabel ? ObjectId.Empty : point.Sheet, anchor.Name));
        }

        foreach (var sheet in document.Sheets)
        {
            foreach (var tap in sheet.Taps.Where(t => t.Nets is not null))
            {
                if (Join(sheet, tap) is { } problem)
                {
                    diagnostics.Add(problem.For(tap.Id));
                }
            }
        }

        Diagnostic? Join(Sheet sheet, BusTap tap)
        {
            var (from, to) = (new PointKey(sheet.Id, tap.BusEnd), new PointKey(sheet.Id, tap.NetEnd));
            if (!BusName.TryParseRange(tap.Nets, out var first, out var last))
            {
                return Diagnostic.Error(BusTapCode, $"{tap.Nets} is not a net of a bus; write a number such as 3, or 7:4 for several.");
            }

            if (BusAt(from) is not { } bus)
            {
                return Diagnostic.Error(BusTapCode, $"The tap for net {tap.Nets} is not on a bus. Put it on a wire with a label such as D[7:0].");
            }

            var target = BusAt(to);
            var range = SheetBuses.RangeOf(tap);
            if (target is { } wire && wire.Name.Width != (range?.Width ?? 0))
            {
                return Diagnostic.Error(BusWidthCode, $"The tap takes {NetCount(range?.Width ?? 1)} off {TitleOf(bus)}, but its wire is {TitleOf(wire)}, which has {NetCount(wire.Name.Width)}.");
            }

            var numbers = range?.Numbers ?? [first];
            if (numbers.Where(n => bus.Name.PlaceOf(n) is null).Select(n => (int?)n).FirstOrDefault() is { } missing)
            {
                return Diagnostic.Error(BusTapCode, $"{TitleOf(bus, atStart: true)} has no net {missing}.");
            }

            var nets = NetsAt(from, bus);
            var ends = target is { } several ? NetsAt(to, several) : [to];
            foreach (var (number, end) in numbers.Zip(ends))
            {
                points.Union(nets[bus.Name.PlaceOf(number)!.Value], end);
            }

            return null;
        }

        // Jumpers give a net a second name on purpose. The name at the second pin wins, as in LTspice.
        var replaced = new HashSet<ObjectId>();
        for (var i = 0; i + 1 < pinPoints.Count; i++)
        {
            if (pinPoints[i] is not { Index: 0, Resolved: { IsJumper: true, Pins.Count: 2 } })
            {
                continue;
            }

            var (from, to) = (pinNets[i].Point, pinNets[i + 1].Point);
            var (first, second, zero) = (points.Find(points.Node(from)), points.Find(points.Node(to)), points.Find(groundRoot));
            if (first == second)
            {
                continue;
            }

            var before = anchors.Where(a => points.Find(points.Node(a.Point)) == first).Select(a => a.Anchor.Item.Id).ToList();
            var after = anchors.Where(a => points.Find(points.Node(a.Point)) == second).Select(a => a.Anchor.Item.Id).ToList();
            if (after.Count > 0 || second == zero)
            {
                replaced.UnionWith(before);
            }

            if (first == zero)
            {
                replaced.UnionWith(after);
            }

            points.Union(from, to);
        }

        // A tap without a number leaves it to the wire's label.
        foreach (var sheet in document.Sheets)
        {
            foreach (var tap in sheet.Taps.Where(t => t.Nets is null))
            {
                var (from, to) = (new PointKey(sheet.Id, tap.BusEnd), new PointKey(sheet.Id, tap.NetEnd));
                if (BusAt(from) is not { } bus)
                {
                    diagnostics.Add(Diagnostic.Warning(BusTapCode, "This bus tap is not on a bus. Put it on a wire with a label such as D[7:0].").For(tap.Id));
                    continue;
                }

                var onBus = NetsAt(from, bus).Select(n => points.Find(points.Node(n))).ToHashSet();
                if ((BusAt(to) is { } wire ? NetsAt(to, wire) : [to]).Any(n => !onBus.Contains(points.Find(points.Node(n)))))
                {
                    diagnostics.Add(Diagnostic.Warning(BusTapCode, $"The wire at this tap is not a net of {TitleOf(bus)}. Give the tap a number, or the wire a label.").For(tap.Id));
                }
            }
        }

        // Group everything by root.
        var groups = new Dictionary<int, Group>();
        Group GroupOf(PointKey key)
        {
            var root = points.Find(points.Node(key));
            if (!groups.TryGetValue(root, out var group))
            {
                groups[root] = group = new Group(key.Sheet);
            }

            return group;
        }

        foreach (var sheet in document.Sheets)
        {
            foreach (var (id, at) in sheet.Wires.Select(w => (w.Id, w.A)).Concat(sheet.Taps.Select(t => (t.Id, t.NetEnd))))
            {
                var point = new PointKey(sheet.Id, at);
                if (BusAt(point) is not { } bus)
                {
                    GroupOf(point).Objects.Add((id, -1));
                    continue;
                }

                busObjects[id] = (bus, NetsAt(point, bus));
                foreach (var (number, net) in bus.Name.Numbers.Zip(busObjects[id].Nets))
                {
                    GroupOf(net).Objects.Add((id, number));
                }
            }
        }

        foreach (var (pin, point) in pinNets)
        {
            GroupOf(point).Pins.Add(pin);
        }

        foreach (var (anchor, point) in anchors)
        {
            GroupOf(point).Anchors.Add(anchor);
        }

        var ground = groups.GetValueOrDefault(points.Find(groundRoot));
        var nets = new List<Net>();
        var globalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0" };
        var scopes = new Dictionary<ObjectId, HashSet<string>>();
        ObjectId ScopeOf(Group group) => hierarchy.IsBlock(group.Sheet) ? group.Sheet : ObjectId.Empty;
        HashSet<string> NamesOf(Group group) =>
            scopes.TryGetValue(ScopeOf(group), out var names) ? names : scopes[ScopeOf(group)] = new(StringComparer.OrdinalIgnoreCase);

        // A global name is taken in every scope; it is given out before the others, so checking the scopes is not needed.
        bool Claim(Group group, string name) =>
            group.IsGlobal ? globalNames.Add(name) : !globalNames.Contains(name) && NamesOf(group).Add(name);

        var said = new HashSet<string>(); // one line for a bus, not one for each of its nets
        var unnamed = new List<Group>();
        var named = new List<(Group Group, string Name, NetNameSource Source)>();

        foreach (var group in groups.Values.Where(g => g.Pins.Count > 0 || g.Objects.Count > 0 || g.Anchors.Count > 0))
        {
            if (ReferenceEquals(group, ground))
            {
                var shorted = group.Anchors
                    .Where(a => !replaced.Contains(a.Item.Id) && !IsGroundName(a.Name))
                    .ToList();
                if (shorted.Count > 0)
                {
                    var names = shorted.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase);
                    diagnostics.Add(Diagnostic.Warning(MultipleNamesCode, $"{string.Join(", ", names)} is connected to ground (node 0).")
                        .For([.. shorted.Select(a => a.Item.Id)]));
                }

                nets.Add(group.ToNet("0", NetNameSource.Ground));
                continue;
            }

            if (NameOf(group, hierarchy.HasBlocks, replaced, said, diagnostics) is { } name)
            {
                named.Add((group, name.Name, name.Source));
            }
            else
            {
                unnamed.Add(group);
            }
        }

        // Separate nets with the same name (local labels on two sheets, a local and a global label):
        // global labels keep the name first, then local labels, then ports, each in key order. With blocks, every
        // net with a global label goes first, because its name has to be free on all sheets.
        foreach (var (group, baseName, source) in named
            .OrderBy(n => n.Group.IsGlobal ? 0 : 1)
            .ThenBy(n => n.Source == NetNameSource.GlobalLabel ? 0 : (int)n.Source)
            .ThenBy(n => n.Group.Key))
        {
            var name = baseName;
            for (var n = 2; !Claim(group, name); n++)
            {
                // D_2[3], so that it still is a net of a bus.
                name = BusName.TryParseNet(baseName, out var ofBus, out var number) ? BusName.NetOf($"{ofBus}_{n}", number) : $"{baseName}_{n}";
            }

            if (name != baseName && IsNew(said, NameClashCode, group))
            {
                diagnostics.Add(Diagnostic.Warning(NameClashCode, $"Another net is already named {baseName}; this one is netlisted as {name}.")
                    .For([.. group.Anchors.Select(a => a.Item.Id)]));
            }

            nets.Add(group.ToNet(name, source));
        }

        // Auto names in order of each net's oldest object, so adding something elsewhere keeps them.
        var counters = new Dictionary<ObjectId, int>();
        foreach (var group in unnamed.OrderBy(g => g.Key))
        {
            var counter = counters.GetValueOrDefault(ScopeOf(group));
            string name;
            do
            {
                name = "N" + (++counter).ToString("000", CultureInfo.InvariantCulture);
            }
            while (!Claim(group, name));

            counters[ScopeOf(group)] = counter;
            nets.Add(group.ToNet(name, NetNameSource.Auto));
        }

        var ordered = nets
            .OrderBy(n => n.IsGround ? 0 : 1)
            .ThenBy(n => n.NameSource == NetNameSource.Auto ? 1 : 0)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
        return new ConnectivityResult(ordered, [.. diagnostics], busObjects.ToDictionary(
            b => b.Key,
            b => new Bus(b.Value.Bus.Name, b.Value.Bus.IsName, [.. b.Value.Nets.Select(n => GroupOf(n).Net!)])));
    }

    private static string NetCount(int count) => count == 1 ? "1 net" : $"{count.ToString(CultureInfo.InvariantCulture)} nets";

    private static string TitleOf(BusSource bus, bool atStart = false) => $"{(atStart ? bus.IsName ? "The" : "A" : bus.IsName ? "the" : "a")} bus{(bus.IsName ? $" {bus.Name}" : "")}";

    /// <summary>Whether this was not said yet about the labels of a group. The nets of a bus have the same labels.</summary>
    private static bool IsNew(HashSet<string> said, string code, Group group) =>
        group.Anchors.Exists(a => a.Number < 0) || said.Add(code + string.Join(' ', group.Anchors.Select(a => a.Item.Id).Order()));

    private static (string Name, NetNameSource Source)? NameOf(Group group, bool preferGlobal, HashSet<ObjectId> replaced, HashSet<string> said, DiagnosticCollector diagnostics)
    {
        var candidates = group.Anchors
            .Select(a => (a.Name, a.FullName, a.Source, Replaced: replaced.Contains(a.Item.Id)))
            .OrderBy(c => preferGlobal && c.Source == NetNameSource.GlobalLabel ? 0 : 1) // one name for all sheets
            .ThenBy(c => c.Replaced)
            .ThenBy(c => c.Source)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var distinct = candidates.Where((c, i) => i == 0 || !c.Replaced).DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count > 1 && IsNew(said, MultipleNamesCode, group))
        {
            var isBus = group.Anchors.TrueForAll(a => a.Number >= 0);
            var names = distinct.Select(c => isBus ? c.FullName : c.Name).ToList();
            diagnostics.Add(Diagnostic.Warning(MultipleNamesCode,
                $"{(isBus ? "Bus" : "Net")} {names[0]} is also named {string.Join(", ", names.Skip(1))}: these names are shorted together.")
                .For([.. group.Anchors.Select(a => a.Item.Id)]));
        }

        return (candidates[0].Name, candidates[0].Source);
    }

    private static readonly PointKey GroundKey = new(ObjectId.Empty, new GridPoint(int.MinValue, int.MinValue));

    // Names live outside the grid: one key per name and scope (ObjectId.Empty is the global scope).
    private static PointKey NameKey(ObjectId sheet, string name) => new(sheet, default, name.ToUpperInvariant());

    /// <summary>A point, or something that has none: a name, and a net of a bus by its <paramref name="Place"/>.</summary>
    private readonly record struct PointKey(ObjectId Sheet, GridPoint Point, string? Name = null, int Place = -1);

    private readonly record struct PinPoint(ComponentInstance Component, int Index, ResolvedPins Resolved, PointKey Point);

    /// <summary>A label or port, as the name of one net.</summary>
    /// <param name="Item">The label or port.</param>
    /// <param name="Name">The name of the net.</param>
    /// <param name="FullName">The whole name, which is that of a bus when the net is one of several.</param>
    /// <param name="Source">What it is.</param>
    /// <param name="Number">The number of the net in the bus it is on, or -1.</param>
    private sealed record Anchor(SheetObject Item, string Name, string FullName, NetNameSource Source, int Number = -1);

    private sealed class Group(ObjectId sheet)
    {
        /// <summary>The sheet of the first point found; the only one unless the group is ground or <see cref="IsGlobal"/>.</summary>
        public ObjectId Sheet { get; } = sheet;

        public bool IsGlobal => Anchors.Exists(a => a.Source == NetNameSource.GlobalLabel);

        /// <summary>The net it became.</summary>
        public Net? Net { get; private set; }

        public List<PinRef> Pins { get; } = [];

        /// <summary>The wires and taps, each with the number of the net in it when it is a bus, or -1.</summary>
        public List<(ObjectId Id, int Number)> Objects { get; } = [];

        public List<Anchor> Anchors { get; } = [];

        // Wires, labels, ports and taps belong to one net each, or to one for each number, so the oldest of them identifies it;
        // a net of pins only is identified by its first pin (a pin is on exactly one net).
        public NetKey Key =>
            Objects.Count > 0 || Anchors.Count > 0
                ? Objects.Concat(Anchors.Select(a => (a.Item.Id, a.Number))).Select(o => new NetKey(o.Item1, Number: o.Item2)).Min()
                : Pins.Select(p => new NetKey(p.Component, p.Index)).Min();

        public Net ToNet(string name, NetNameSource source) => Net =
            new(name, source,
                [.. Pins.Distinct().OrderBy(p => p.Component).ThenBy(p => p.Index)],
                [.. Objects.Select(o => o.Id).Concat(Anchors.Select(a => a.Item.Id)).Distinct().Order()])
            { Key = Key, Sheet = source == NetNameSource.Ground || IsGlobal ? null : Sheet };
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
