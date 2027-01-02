using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Connectivity;

namespace Melange.Application.Export;

/// <summary>
/// Gives buses the labels LTspice needs. There only a label makes a wire a bus: without one all nets of a pin that is a bus are
/// one node, and a tap does not join anything.
/// </summary>
internal static partial class BusLabels
{
    public static SchematicDocument Add(Project project, IComponentCatalog library, INetlistDialect dialect)
    {
        var document = project.Schematic;
        var catalog = BlockCatalog.For(library, document);
        var pins = new CatalogPinResolver(catalog);
        var before = new NetExtractor(pins).Extract(document);
        var names = document.Sheets.SelectMany(s => s.Labels.Select(l => l.Name).Concat(s.Ports.Select(p => p.Name))).Select(n => n.Split('[')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasNew = false;
        foreach (var sheet in document.Sheets)
        {
            var buses = SheetBuses.Compute(sheet, pins);
            var done = new HashSet<NetKey>();
            var labels = new List<SheetObject>();
            foreach (var component in sheet.Components)
            {
                foreach (var (pin, index) in (pins.Resolve(component)?.Pins ?? []).Select((p, i) => (p, i)).Where(p => p.p.Bus is { Place: 0 }))
                {
                    var at = component.Position + component.Orientation.Apply(pin.Offset);
                    var wires = sheet.Wires.Where(w => w.Segment.Contains(at)).ToList();
                    var isNamed = wires.Exists(w => before.BusOf(w.Id)?.IsNamed == true)
                        || sheet.Labels.Any(l => l.Anchor == at && BusName.TryParse(l.Name, out _)) || sheet.Ports.Any(p => p.Anchor == at && BusName.TryParse(p.Name, out _));
                    if (isNamed || before.NetOf(component.Id, index) is not { } first || !done.Add(first.Key))
                    {
                        continue;
                    }

                    // Labels elsewhere can name its nets already, such as those of the bus that this one is tapped off.
                    var on = Enumerable.Range(index, pin.Bus!.Value.Name.Width).Select(i => before.NetOf(component.Id, i)!).ToList();
                    if (on.TrueForAll(n => n.NameSource != NetNameSource.Auto) && RangeOf(on) is { } given)
                    {
                        labels.Add(new NetLabel(ObjectId.NewId(), at, given));
                        continue;
                    }

                    var number = 1;
                    while (!names.Add($"bus{number}"))
                    {
                        number++;
                    }

                    // With the numbers of the wire, which its taps go by.
                    var name = wires.Select(w => buses.NameOf(w.Id)).FirstOrDefault(n => n is not null) ?? pin.Bus!.Value.Name;
                    labels.Add(new NetLabel(ObjectId.NewId(), at, (name with { Base = $"bus{number}" }).ToString()));
                    hasNew = true;
                }
            }

            document = document.UpdateSheet(sheet.Id, s => s.With(labels));
        }

        document = hasNew ? KeepNumbers(project, document, before, catalog, dialect) : document;

        // The wire of a tap gets the name of its net. What has one already is given the same by the export.
        var nets = new NetExtractor(new CatalogPinResolver(BlockCatalog.For(library, document))).Extract(document);
        foreach (var sheet in document.Sheets)
        {
            var labels = sheet.Taps.Where(t => t.Nets is not null && !IsLabelled(sheet, t.NetEnd)).DistinctBy(t => t.NetEnd)
                .Select(t => (t.NetEnd, Name: nets.BusOf(t.Id) is { } bus ? RangeOf(bus.Nets) : nets.NetAt(t.Id)?.Name))
                .Where(t => t.Name is not null).Select(t => (SheetObject)new NetLabel(ObjectId.NewId(), t.NetEnd, t.Name!)).ToList();
            document = document.UpdateSheet(sheet.Id, s => s.With(labels));
        }

        return document;
    }

    /// <summary>The name of the bus with these nets; null when they are not numbered in a row.</summary>
    private static string? RangeOf(IReadOnlyList<Net> nets) => BusName.Of([.. nets.Select(n => n.Name)])?.ToString();

    /// <summary>Nets without a label are numbered, and those of the buses no longer are. The others that a text mentions get their number as a label.</summary>
    private static SchematicDocument KeepNumbers(Project project, SchematicDocument document, ConnectivityResult before, BlockCatalog catalog, INetlistDialect dialect)
    {
        var texts = document.Sheets.SelectMany(s => s.Directives.Select(d => d.Text).Concat(s.Components.SelectMany(c => c.Properties.Values)))
            .Concat(project.Profiles.SelectMany(p => dialect.ProfileLines(new Elaborator(catalog).Elaborate(project.Schematic, p with { Tolerance = null }, "Names", dialect).Document)));
        var words = texts.SelectMany(t => Numbered().Matches(t)).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var net in before.Nets.Where(n => n.NameSource == NetNameSource.Auto && words.Contains(n.Name)))
        {
            foreach (var sheet in document.Sheets)
            {
                var place = net.Objects.Where(o => before.BusOf(o) is null).Select(o => sheet.Find(o)).OfType<Wire>().Select(w => (GridPoint?)w.A).FirstOrDefault()
                    ?? net.Pins.Select(p => sheet.Find(p.Component) is ComponentInstance part && catalog.Find(part.Definition.ToString())?.For(part.Properties)?.Pins[p.Index] is { Bus: null } pin
                        ? part.Position + part.Orientation.Apply(pin.Position) : (GridPoint?)null).FirstOrDefault(p => p is not null);
                if (place is { } at)
                {
                    document = document.UpdateSheet(sheet.Id, s => s.With([new NetLabel(ObjectId.NewId(), at, net.Name)]));
                    break;
                }
            }
        }

        return document;
    }

    /// <summary>Whether something names the wire at a point.</summary>
    private static bool IsLabelled(Sheet sheet, GridPoint at)
    {
        var (open, seen) = (new Queue<GridPoint>([at]), new HashSet<ObjectId>());
        var anchors = sheet.Labels.Select(l => l.Anchor).Concat(sheet.Ports.Select(p => p.Anchor)).ToHashSet();
        while (open.TryDequeue(out var point))
        {
            if (anchors.Contains(point))
            {
                return true;
            }

            foreach (var wire in sheet.Wires.Where(w => w.Segment.Contains(point) && seen.Add(w.Id)))
            {
                foreach (var next in anchors.Concat(sheet.Wires.SelectMany(w => new[] { w.A, w.B })).Where(wire.Segment.Contains))
                {
                    open.Enqueue(next);
                }
            }
        }

        return false;
    }

    [GeneratedRegex(@"\bN\d{3,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();
}
