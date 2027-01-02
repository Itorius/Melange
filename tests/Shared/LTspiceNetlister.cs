using Melange.Core.Geometry;
using Melange.Formats.LTspice.Schematics;
using Melange.Formats.LTspice.Symbols;

namespace Melange.Testing;

/// <summary>
/// The netlist LTspice makes of a schematic and the symbols next to it, for tests without LTspice: name, nodes, then the
/// attributes in LTspice's order. Nets without a label are <c>?1</c>, <c>?2</c>...
/// </summary>
internal sealed class LTspiceNetlister(IReadOnlyDictionary<string, string> files, Func<string, AsySymbol> installed)
{
    /// <summary>A line without its nodes, and the nodes.</summary>
    public sealed record Line(string Name, IReadOnlyList<string> Nodes, string Rest);

    public List<Line> Parts(string schematic)
    {
        var asc = AscReader.Read(files[schematic + ".asc"]);
        var parts = asc.Symbols.Select(s => (Instance: s, Symbol: Symbol(s.Name))).ToList();
        var joined = new Dictionary<GridPoint, GridPoint>();
        foreach (var point in parts.SelectMany(p => p.Symbol.Pins.Select(pin => At(p.Instance, pin))).Concat(asc.Flags.Select(f => f.Position)).Concat(asc.Wires.SelectMany(w => new[] { w.A, w.B })).ToList())
        {
            foreach (var wire in asc.Wires.Where(w => IsOn(point, w)))
            {
                Join(point, wire.A);
                Join(point, wire.B);
            }
        }

        foreach (var same in asc.Flags.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var flag in same)
            {
                Join(flag.Position, same.First().Position);
            }
        }

        var names = asc.Flags.GroupBy(f => Root(f.Position)).ToDictionary(g => g.Key, g => g.First().Name);
        return [.. parts.Select(p =>
        {
            var nodes = p.Symbol.Pins.OrderBy(pin => int.Parse(pin.Attributes["SpiceOrder"], System.Globalization.CultureInfo.InvariantCulture)).SelectMany(pin => Pin(pin.Name, Node(At(p.Instance, pin)))).ToList();
            var prefix = Attribute(p, "Prefix");
            if (prefix is "MN" or "MP" && nodes.Count == 3)
            {
                nodes.Add(nodes[2]);
            }

            var isBlock = p.Symbol.SymbolType == "BLOCK";
            var letter = isBlock ? "X" : prefix[..1];
            var name = p.Instance.Attributes["InstName"];
            string[] rest = isBlock
                ? [p.Instance.Name, Attribute(p, "SpiceLine")]
                : [.. new[] { "SpiceModel", "Value", "Value2", "SpiceLine", "SpiceLine2" }.Select(a => Attribute(p, a))];
            return new Line(name.StartsWith(letter, StringComparison.OrdinalIgnoreCase) ? name : $"{letter}§{name}", nodes, string.Join(' ', rest.Where(r => r.Length > 0)));
        })];

        // A bus joins by place. A wire is one only by its label; without, all nets of the pin are one node.
        static IEnumerable<string> Pin(string? pin, string node) =>
            Melange.Core.BusName.TryParse(pin, out var bus) ? Melange.Core.BusName.TryParse(node, out var wire) ? wire.Nets.Take(bus.Width) : Enumerable.Repeat(node, bus.Width) : [node];

        string Node(GridPoint point)
        {
            var root = Root(point);
            if (!names.TryGetValue(root, out var node))
            {
                names[root] = node = $"?{names.Count}";
            }

            return node;
        }

        GridPoint Root(GridPoint point)
        {
            while (joined.TryGetValue(point, out var next))
            {
                point = next;
            }

            return point;
        }

        void Join(GridPoint a, GridPoint b)
        {
            (a, b) = (Root(a), Root(b));
            if (a != b)
            {
                joined[a] = b;
            }
        }
    }

    public AsySymbol Symbol(string name) => files.TryGetValue(name + ".asy", out var text) ? AsyReader.Read(text) : installed(name);

    private static string Attribute((AscSymbol Instance, AsySymbol Symbol) part, string name) =>
        part.Instance.Attributes.GetValueOrDefault(name) ?? part.Symbol.Attributes.GetValueOrDefault(name) ?? "";

    private static GridPoint At(AscSymbol part, AsyPin pin) => Orientation.Parse(part.Orientation).Apply(pin.Position) + part.Position;

    private static bool IsOn(GridPoint p, AscWire wire) =>
        new GridRect(wire.A, wire.B).Contains(p) && (long)(wire.B.X - wire.A.X) * (p.Y - wire.A.Y) == (long)(wire.B.Y - wire.A.Y) * (p.X - wire.A.X);
}
