using System.Collections.Immutable;
using Melange.Core.Geometry;

namespace Melange.Schematic.Hierarchy;

/// <summary>A pin of a block: one port name of its sheet.</summary>
/// <param name="Name">The port's name.</param>
/// <param name="Position">Where the pin is, relative to the block's origin.</param>
/// <param name="Direction">The port's direction.</param>
public sealed record BlockPin(string Name, GridPoint Position, PortDirection Direction);

/// <summary>
/// The pins a sheet has when it is used as a block: one per port name, oldest port first. Ports with a stored
/// <see cref="Port.Pin"/> keep that place. The others go below the pins already there, inputs and bidirectional ports on
/// the left and outputs on the right.
/// </summary>
public static class BlockPins
{
    /// <summary>The distance between two pins on one side.</summary>
    public const int Pitch = 32;

    /// <summary>The distance between the left and the right pins of a new block.</summary>
    public const int Width = 160;

    public static ImmutableArray<BlockPin> Of(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        // Two pins cannot share a place, as copies of a port would: the oldest keeps it.
        // Ports with the same name are the same net, so they make one pin; one with a stored place speaks for the others.
        var ports = sheet.Ports
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.FirstOrDefault(p => p.Pin is not null) ?? g.First())
            .OrderBy(p => p.Id)
            .ToList();

        var stored = new Dictionary<GridPoint, Port>();
        foreach (var port in ports.Where(p => p.Pin is not null))
        {
            stored.TryAdd(port.Pin!.Value, port);
        }

        var taken = stored.Keys.ToList();
        var pins = ImmutableArray.CreateBuilder<BlockPin>(ports.Count);
        foreach (var port in ports)
        {
            if (port.Pin is not { } position || stored[position] != port)
            {
                taken.Add(position = FreePlace(taken, port.Direction));
            }

            pins.Add(new BlockPin(port.Name, position, port.Direction));
        }

        return pins.ToImmutable();
    }

    /// <summary>The sheet with the place of every pin stored in its ports, so that later changes do not move them.</summary>
    public static Sheet Store(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var places = Of(sheet).ToDictionary(p => p.Name, p => p.Position, StringComparer.OrdinalIgnoreCase);
        return sheet.With(sheet.Ports.Where(p => p.Pin != places[p.Name]).Select(p => p with { Pin = places[p.Name] }).ToList());
    }

    /// <summary>The place for a new pin next to those at <paramref name="taken"/>.</summary>
    public static GridPoint FreePlace(IReadOnlyCollection<GridPoint> taken, PortDirection direction)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var left = taken.Count == 0 ? 0 : Math.Min(0, taken.Min(p => p.X));
        var right = Math.Max(left + Width, taken.Count == 0 ? 0 : taken.Max(p => p.X));
        var x = direction == PortDirection.Output ? right : left;
        var column = taken.Where(p => p.X == x).ToList();
        return new GridPoint(x, column.Count == 0 ? 0 : column.Max(p => p.Y) + Pitch);
    }
}
