using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Schematic.Connectivity;

/// <summary>Something that makes the wire at a point a bus, and numbers its nets.</summary>
/// <param name="At">The point.</param>
/// <param name="Name">The bus it says it is.</param>
/// <param name="Rank">What counts first when several things on a wire name it: a label, a port, a global label, a tap, a pin.</param>
/// <param name="Id">The object.</param>
internal readonly record struct BusSource(GridPoint At, BusName Name, int Rank, ObjectId Id)
{
    /// <summary>Whether it gives the nets their names too.</summary>
    public bool IsName => Rank < 3;
}

/// <summary>
/// Which wires of one sheet are buses, for drawing and for tools. A wire is a bus when something on it is one: a label or
/// port with a name such as <c>D[7:0]</c>, a tap that takes several nets, or a pin that is a bus. Nothing is stored in the
/// wire. <see cref="NetExtractor"/> goes by the same things.
/// </summary>
public sealed class SheetBuses
{
    private readonly Dictionary<ObjectId, BusName> _wires;

    private SheetBuses(Dictionary<ObjectId, BusName> wires) => _wires = wires;

    public static SheetBuses Empty { get; } = new([]);

    /// <summary>Whether a wire is a bus.</summary>
    public bool IsBus(ObjectId wire) => _wires.ContainsKey(wire);

    /// <summary>What numbers the nets of a wire that is a bus; null for another.</summary>
    public BusName? NameOf(ObjectId wire) => _wires.TryGetValue(wire, out var name) ? name : null;

    public static SheetBuses Compute(Sheet sheet, IPinResolver pins)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(pins);
        var sources = Sources(sheet, pins).OrderBy(s => s.Rank).ThenBy(s => s.Id).ToList();
        if (sources.Count == 0)
        {
            return Empty;
        }

        var wires = sheet.Wires.ToList();
        var points = wires.SelectMany(w => new[] { w.A, w.B })
            .Concat(sheet.Labels.Select(l => l.Anchor)).Concat(sheet.Ports.Select(p => p.Anchor)).Concat(sheet.Taps.SelectMany(t => new[] { t.BusEnd, t.NetEnd }))
            .Concat(sheet.Components.SelectMany(c => pins.Resolve(c)?.Pins.Select(p => c.Position + c.Orientation.Apply(p.Offset)) ?? []))
            .Distinct().ToList();

        var found = new Dictionary<ObjectId, BusName>();
        foreach (var source in sources)
        {
            var open = new Queue<GridPoint>([source.At]);
            while (open.TryDequeue(out var at))
            {
                foreach (var wire in wires.Where(w => w.Segment.Contains(at) && !found.ContainsKey(w.Id)).ToList())
                {
                    found[wire.Id] = source.Name;
                    foreach (var point in points.Where(wire.Segment.Contains))
                    {
                        open.Enqueue(point);
                    }
                }
            }
        }

        return new SheetBuses(found);
    }

    internal static IEnumerable<BusSource> Sources(Sheet sheet, IPinResolver pins)
    {
        foreach (var label in sheet.Labels)
        {
            if (BusName.TryParse(label.Name, out var name))
            {
                yield return new BusSource(label.Anchor, name, label.Scope == LabelScope.Local ? 0 : 2, label.Id);
            }
        }

        foreach (var port in sheet.Ports)
        {
            if (BusName.TryParse(port.Name, out var name))
            {
                yield return new BusSource(port.Anchor, name, 1, port.Id);
            }
        }

        foreach (var tap in sheet.Taps)
        {
            if (RangeOf(tap) is { } range)
            {
                yield return new BusSource(tap.NetEnd, range, 3, tap.Id);
            }
        }

        foreach (var component in sheet.Components)
        {
            foreach (var pin in pins.Resolve(component)?.Pins ?? [])
            {
                if (pin.Bus is { Place: 0 } bus)
                {
                    yield return new BusSource(component.Position + component.Orientation.Apply(pin.Offset), bus.Name, 4, component.Id);
                }
            }
        }
    }

    /// <summary>The nets a tap takes off a bus when it is several, which makes its wire a bus too.</summary>
    internal static BusName? RangeOf(BusTap tap) =>
        tap.Nets?.Contains(':', StringComparison.Ordinal) == true && BusName.TryParseRange(tap.Nets, out var first, out var last) ? new BusName("tap", first, last) : null;
}
