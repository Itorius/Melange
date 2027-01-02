using System.Collections.Immutable;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Connectivity;

namespace Melange.Application.Models;

/// <summary>A code block on a sheet whose pins are at other places since its source changed.</summary>
/// <param name="Component">The block.</param>
/// <param name="Pins">The pins that had a connection and no longer have it there.</param>
public sealed record MovedPins(ComponentInstance Component, ImmutableArray<string> Pins);

/// <summary>What a change of the sources does to the sheets, where the wires stay as they are.</summary>
public static class CodeBlockChanges
{
    /// <summary>The blocks that lost a connection, or may have another one now.</summary>
    public static IReadOnlyList<MovedPins> Find(SchematicDocument before, SchematicDocument after, IComponentCatalog library)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var (old, now) = (BlockCatalog.For(library, before), BlockCatalog.For(library, after));
        var changed = after.Sheets.SelectMany(s => s.Components).Where(c => c.Definition.IsCode)
            .Select(c => (Component: c, Old: old.Find(c.Definition.ToString())?.For(c.Properties), Now: now.Find(c.Definition.ToString())?.For(c.Properties)))
            .Where(c => c.Old is not null && !ReferenceEquals(c.Old, c.Now))
            .Select(c => (c.Component, Moved: c.Old!.Pins.Index().Where(p => c.Now?.Pins.Any(n => n.Name == p.Item.Name && n.Position == p.Item.Position) != true).ToList()))
            .Where(c => c.Moved.Count > 0)
            .ToList();
        if (changed.Count == 0)
        {
            return [];
        }

        var nets = new NetExtractor(new CatalogPinResolver(old)).Extract(before);
        return
        [
            .. changed.Select(c => new MovedPins(c.Component,
                [.. c.Moved.Where(p => nets.NetOf(c.Component.Id, p.Index) is { } net && net.Pins.Length + net.Objects.Length > 1).Select(p => p.Item.Bus is { } bit ? bit.Name.ToString() : p.Item.Name).Distinct()]))
                .Where(m => !m.Pins.IsEmpty),
        ];
    }
}
