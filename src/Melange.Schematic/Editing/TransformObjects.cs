using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Schematic.Editing;

/// <summary>
/// Rotates or mirrors objects about a pivot: positions, wire ends and anchors turn around it, and components turn
/// their own orientation too, and so do labels. <see cref="Change"/> R270 turns a quarter counter-clockwise on screen.
/// </summary>
public sealed record TransformObjects(ObjectId SheetId, ImmutableArray<ObjectId> Ids, Orientation Change, GridPoint Pivot) : SchematicEdit
{
    public override string Label => Change.Mirrored ? $"Mirror {Count(Ids, "item")}" : $"Rotate {Count(Ids, "item")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, ApplyTo);
    }

    /// <summary>The sheet with the objects turned, for a live preview.</summary>
    public Sheet ApplyTo(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        RemoveObjects.RequireAll(sheet, Ids);
        return Change == Orientation.R0 ? sheet : sheet.With(Ids.Distinct().Select(id => Transform(sheet.Objects[id], Change, Pivot)));
    }

    /// <summary>One object turned by <paramref name="change"/> about <paramref name="pivot"/>.</summary>
    public static SheetObject Transform(SheetObject item, Orientation change, GridPoint pivot)
    {
        ArgumentNullException.ThrowIfNull(item);
        GridPoint Turn(GridPoint p) => change.Apply(p - pivot) + pivot;
        return item switch
        {
            ComponentInstance c => c with { Position = Turn(c.Position), Orientation = c.Orientation.Then(change) },
            Wire w => w with { A = Turn(w.A), B = Turn(w.B) },
            NetLabel l => l.Turn(change) with { Anchor = Turn(l.Anchor) },
            Port p => p with { Anchor = Turn(p.Anchor) },
            BusTap t => t with { BusEnd = Turn(t.BusEnd), NetEnd = Turn(t.NetEnd) },
            TextItem t => t with { Anchor = Turn(t.Anchor) },
            Directive d => d with { Anchor = Turn(d.Anchor) },
            _ => item,
        };
    }
}

/// <summary>Copies of sheet objects for paste and duplicate: fresh ids, moved, and with designators that are free.</summary>
public static class ObjectCopies
{
    /// <summary>
    /// The objects moved by <paramref name="offset"/> with new ids. A component whose designator is in
    /// <paramref name="usedDesignators"/> (or taken by an earlier copy) gets the next free one with the same prefix.
    /// </summary>
    public static ImmutableArray<SheetObject> Make(IEnumerable<SheetObject> objects, GridPoint offset, IEnumerable<string> usedDesignators, Func<ObjectId>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(usedDesignators);
        newId ??= ObjectId.NewId;
        var used = new HashSet<string>(usedDesignators, StringComparer.OrdinalIgnoreCase);
        var copies = ImmutableArray.CreateBuilder<SheetObject>();
        foreach (var item in objects)
        {
            var moved = item.Translate(offset) with { Id = newId() };
            if (moved is ComponentInstance component)
            {
                var designator = used.Contains(component.Designator) || string.IsNullOrWhiteSpace(component.Designator)
                    ? Designators.Next(Designators.PrefixOf(component.Designator), used)
                    : component.Designator;
                used.Add(designator);
                moved = component with { Designator = designator };
            }

            copies.Add(moved);
        }

        return copies.ToImmutable();
    }

    /// <summary>The couplings of a clip between the copies of its inductors; <see cref="AddCouplings"/> gives them free names.</summary>
    /// <param name="clip">What was copied.</param>
    /// <param name="copies">The copies <see cref="Make"/> gave, in the order of the clip's objects.</param>
    public static ImmutableArray<InductorCoupling> Couplings(SchematicClip clip, ImmutableArray<SheetObject> copies)
    {
        ArgumentNullException.ThrowIfNull(clip);
        var ids = clip.Objects.Zip(copies).ToDictionary(c => c.First.Id, c => c.Second.Id);
        return [.. clip.Couplings.Select(c => c with { Id = ObjectId.NewId(), Inductors = [.. c.Inductors.Select(id => ids[id])] })];
    }

    /// <summary>The top-left corner of the objects' key points (positions, wire ends, anchors), or null for none.</summary>
    public static GridPoint? Corner(IEnumerable<SheetObject> objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        var points = objects.SelectMany(o => o switch
        {
            ComponentInstance c => [c.Position],
            Wire w => new[] { w.A, w.B },
            NetLabel l => [l.Anchor],
            Port p => [p.Anchor],
            BusTap t => [t.BusEnd, t.NetEnd],
            TextItem t => [t.Anchor],
            Directive d => [d.Anchor],
            _ => [],
        });
        return GridRect.Bounds(points)?.Min;
    }
}
