using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;

namespace Melange.Schematic.Editing;

/// <summary>
/// Moves objects by an offset while the wires attached to them stay attached: a wire end that sits on a moved
/// pin or wire end follows it, and a straight wire gets a bend so that it stays horizontal or vertical. A label
/// takes the loose end of a wire along, but never pulls a wire off a part, a port or another wire: there only the
/// label moves. Labels that are not dragged stay on the wire or pin they name when it moves, and taps on their bus, with the
/// wires at their other end.
/// Plan one with <see cref="Plan"/>; the edit itself stores the result so that redo gives the same wires.
/// </summary>
/// <param name="SheetId">The sheet the objects are on.</param>
/// <param name="Ids">The objects being dragged.</param>
/// <param name="Delta">How far they move.</param>
/// <param name="Stretched">The attached wires as they are after the drag (same ids as before).</param>
/// <param name="Added">The bend wires the drag adds.</param>
/// <param name="Followed">The labels that go along with their wire or pin, as they are after the drag.</param>
public sealed record DragObjects(
    ObjectId SheetId,
    ImmutableArray<ObjectId> Ids,
    GridPoint Delta,
    ImmutableArray<Wire> Stretched,
    ImmutableArray<Wire> Added,
    ImmutableArray<NetLabel> Followed = default) : SchematicEdit
{
    public override string Label => $"Move {Count(Ids, "item")}";

    /// <summary>
    /// Works out which wires follow a drag of <paramref name="ids"/> by <paramref name="delta"/>.
    /// </summary>
    /// <param name="sheet">The sheet before the drag.</param>
    /// <param name="ids">The objects being dragged.</param>
    /// <param name="delta">How far they move.</param>
    /// <param name="pins">Finds component pins, so that wires attached to them follow.</param>
    /// <param name="newId">Makes ids for bend wires; <see cref="ObjectId.NewId"/> by default.</param>
    public static DragObjects Plan(Sheet sheet, IEnumerable<ObjectId> ids, GridPoint delta, IPinResolver pins, Func<ObjectId>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(pins);
        newId ??= ObjectId.NewId;

        var moved = ids.Distinct().ToImmutableArray();
        var movedSet = moved.ToHashSet();
        var stretched = ImmutableArray.CreateBuilder<Wire>();
        var added = ImmutableArray.CreateBuilder<Wire>();
        if (delta == GridPoint.Origin)
        {
            return new DragObjects(sheet.Id, moved, delta, stretched.ToImmutable(), added.ToImmutable());
        }

        // Taps go along with the whole stretch of bus they are on.
        foreach (var tap in sheet.Taps.Where(t => !movedSet.Contains(t.Id)).ToList())
        {
            var on = sheet.Wires.Where(w => w.Segment.Contains(tap.BusEnd)).ToList();
            if (on.Count > 0 && on.TrueForAll(w => movedSet.Contains(w.Id)))
            {
                moved = moved.Add(tap.Id);
                movedSet.Add(tap.Id);
            }
        }

        var anchors = new HashSet<GridPoint>();
        var labels = new List<GridPoint>();
        foreach (var id in moved)
        {
            switch (sheet.Find(id))
            {
                case ComponentInstance component:
                    anchors.UnionWith(PinsOf(component, pins));
                    break;
                case Wire wire:
                    anchors.Add(wire.A);
                    anchors.Add(wire.B);
                    break;
                case NetLabel label:
                    labels.Add(label.Anchor);
                    break;
                case Port port:
                    anchors.Add(port.Anchor);
                    break;
                case BusTap tap:
                    anchors.Add(tap.NetEnd); // the bus stays where it is
                    break;
            }
        }

        var held = new HashSet<GridPoint>();
        if (sheet.Labels.Any())
        {
            held = sheet.Components.Where(c => !movedSet.Contains(c.Id)).SelectMany(c => PinsOf(c, pins))
                .Concat(sheet.Ports.Where(p => !movedSet.Contains(p.Id)).Select(p => p.Anchor))
                .ToHashSet();
            var fixedWires = sheet.Wires.Where(w => !movedSet.Contains(w.Id)).ToList();
            anchors.UnionWith(labels.Where(l => !held.Contains(l) && fixedWires.Count(w => w.Segment.Contains(l)) == 1).ToList());
        }

        // Wires with one moving end, before and after the drag; the moving end is B afterwards.
        var bent = new List<(GridSegment Before, GridSegment After)>();
        foreach (var wire in sheet.Wires)
        {
            if (movedSet.Contains(wire.Id))
            {
                continue;
            }

            var aMoves = anchors.Contains(wire.A);
            var bMoves = anchors.Contains(wire.B);
            if (aMoves && bMoves)
            {
                stretched.Add(wire with { A = wire.A + delta, B = wire.B + delta });
            }
            else if (aMoves || bMoves)
            {
                var fixedEnd = aMoves ? wire.B : wire.A;
                var movingEnd = aMoves ? wire.A : wire.B;
                var (main, bend) = Follow(wire.Segment, fixedEnd, movingEnd, movingEnd + delta);
                bent.Add((wire.Segment, main));
                stretched.Add(aMoves ? wire with { A = main.B, B = main.A } : wire with { A = main.A, B = main.B });
                if (bend is { } extra)
                {
                    added.Add(new Wire(newId(), extra.A, extra.B));
                }
            }
        }

        var stretchedIds = stretched.Select(w => w.Id).ToHashSet();
        var staying = sheet.Wires.Where(w => !movedSet.Contains(w.Id) && !stretchedIds.Contains(w.Id)).ToList();
        var whole = sheet.Wires.Where(w => movedSet.Contains(w.Id) || (anchors.Contains(w.A) && anchors.Contains(w.B))).ToList();
        var followed = ImmutableArray.CreateBuilder<NetLabel>();
        foreach (var label in sheet.Labels.Where(l => !movedSet.Contains(l.Id)))
        {
            var at = label.Anchor;
            if (held.Contains(at) || staying.Exists(w => w.Segment.Contains(at)))
            {
                continue; // What it names is still there.
            }

            if (anchors.Contains(at) || whole.Exists(w => w.Segment.Contains(at)))
            {
                followed.Add(label with { Anchor = at + delta });
            }
            else if (!bent.Exists(b => b.After.Contains(at)) && bent.Where(b => b.Before.Contains(at)).Select(b => (GridPoint?)b.After.B).FirstOrDefault() is { } end)
            {
                followed.Add(label with { Anchor = end }); // The wire became too short to reach it.
            }
        }

        return new DragObjects(sheet.Id, moved, delta, stretched.ToImmutable(), added.ToImmutable(), followed.ToImmutable());
    }

    private static IEnumerable<GridPoint> PinsOf(ComponentInstance component, IPinResolver pins) =>
        pins.Resolve(component)?.Pins.Select(pin => component.Orientation.Apply(pin.Offset) + component.Position) ?? [];

    /// <summary>
    /// The wire from <paramref name="fixedEnd"/> after its other end moves to <paramref name="target"/>, plus a bend
    /// wire when one straight wire cannot reach it. The main segment runs from the fixed end.
    /// </summary>
    private static (GridSegment Main, GridSegment? Bend) Follow(GridSegment original, GridPoint fixedEnd, GridPoint movingEnd, GridPoint target)
    {
        if (target.X == fixedEnd.X || target.Y == fixedEnd.Y || (!original.IsHorizontal && !original.IsVertical))
        {
            return (new GridSegment(fixedEnd, target), null);
        }

        // Keep the wire's direction and turn the corner at the moved end, like a rubber band on a grid.
        var corner = original.IsHorizontal ? new GridPoint(target.X, fixedEnd.Y) : new GridPoint(fixedEnd.X, target.Y);
        return (new GridSegment(fixedEnd, corner), new GridSegment(corner, target));
    }

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, ApplyTo);
    }

    /// <summary>The sheet after the drag, for a live preview.</summary>
    public Sheet ApplyTo(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        RemoveObjects.RequireAll(sheet, Ids);
        if (Delta == GridPoint.Origin)
        {
            return sheet;
        }

        var stretched = Stretched.IsDefault ? [] : Stretched;
        foreach (var wire in stretched)
        {
            if (sheet.Find(wire.Id) is not Wire)
            {
                throw new EditException($"Sheet '{sheet.Name}' has no wire with id {wire.Id}.");
            }
        }

        var followed = Followed.IsDefault ? [] : Followed;
        foreach (var label in followed)
        {
            if (sheet.Find(label.Id) is not NetLabel)
            {
                throw new EditException($"Sheet '{sheet.Name}' has no label with id {label.Id}.");
            }
        }

        var added = Added.IsDefault ? [] : Added;
        foreach (var wire in added)
        {
            if (sheet.Objects.ContainsKey(wire.Id))
            {
                throw new EditException($"An object with id {wire.Id} already exists.");
            }
        }

        return sheet
            .With(Ids.Distinct().Select(id => sheet.Objects[id].Translate(Delta)))
            .With(stretched)
            .With(followed)
            .With(added);
    }
}
