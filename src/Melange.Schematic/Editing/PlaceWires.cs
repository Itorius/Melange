using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Schematic.Editing;

/// <summary>
/// Adds wires and keeps the wire network tidy: a new wire end that lands inside an existing wire splits it in two,
/// and an existing wire end inside a new wire splits the new one, so every T-junction is at wire ends. Wires that
/// only cross are left alone and do not connect. Plan one with <see cref="Plan"/>; the edit stores the result.
/// </summary>
/// <param name="SheetId">The sheet to draw on.</param>
/// <param name="Added">The new wires, including pieces of split wires.</param>
/// <param name="Shortened">Existing wires cut short by a split (same ids as before).</param>
public sealed record PlaceWires(ObjectId SheetId, ImmutableArray<Wire> Added, ImmutableArray<Wire> Shortened) : SchematicEdit
{
    public override string Label => "Add wire";

    /// <summary>Works out the wires to add for <paramref name="segments"/>, splitting where wires meet in a T.</summary>
    /// <param name="sheet">The sheet before the edit.</param>
    /// <param name="segments">The new wire segments; zero-length ones are dropped.</param>
    /// <param name="newId">Makes ids for new wires; <see cref="ObjectId.NewId"/> by default.</param>
    public static PlaceWires Plan(Sheet sheet, IEnumerable<GridSegment> segments, Func<ObjectId>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(segments);
        newId ??= ObjectId.NewId;

        var fresh = segments.Where(s => !s.IsPoint).Distinct().ToList();
        var freshEnds = fresh.SelectMany(s => new[] { s.A, s.B }).ToHashSet();
        var existing = sheet.Wires.ToList();
        var existingEnds = existing.SelectMany(w => new[] { w.A, w.B });

        var added = ImmutableArray.CreateBuilder<Wire>();
        var shortened = ImmutableArray.CreateBuilder<Wire>();
        foreach (var wire in existing)
        {
            var cuts = freshEnds.Where(wire.Segment.ContainsInInterior).ToList();
            if (cuts.Count == 0)
            {
                continue;
            }

            var pieces = Split(wire.Segment, cuts);
            shortened.Add(wire with { A = pieces[0].A, B = pieces[0].B });
            added.AddRange(pieces.Skip(1).Select(p => new Wire(newId(), p.A, p.B)));
        }

        var allEnds = freshEnds.Concat(existingEnds).ToHashSet();
        foreach (var segment in fresh)
        {
            var cuts = allEnds.Where(segment.ContainsInInterior).ToList();
            added.AddRange(Split(segment, cuts).Select(p => new Wire(newId(), p.A, p.B)));
        }

        return new PlaceWires(sheet.Id, added.ToImmutable(), shortened.ToImmutable());
    }

    /// <summary>The segment cut at <paramref name="cuts"/>, in order from A.</summary>
    private static List<GridSegment> Split(GridSegment segment, List<GridPoint> cuts)
    {
        var points = cuts
            .OrderBy(p => Math.Abs((long)p.X - segment.A.X) + Math.Abs((long)p.Y - segment.A.Y))
            .Prepend(segment.A)
            .Append(segment.B)
            .ToList();
        var pieces = new List<GridSegment>(points.Count - 1);
        for (var i = 1; i < points.Count; i++)
        {
            pieces.Add(new GridSegment(points[i - 1], points[i]));
        }

        return pieces;
    }

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, ApplyTo);
    }

    /// <summary>The sheet with the wires added, for a live preview.</summary>
    public Sheet ApplyTo(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var added = Added.IsDefault ? [] : Added;
        var shortened = Shortened.IsDefault ? [] : Shortened;
        if (added.IsEmpty)
        {
            throw new EditException("Nothing to add.");
        }

        foreach (var wire in shortened)
        {
            if (sheet.Find(wire.Id) is not Wire)
            {
                throw new EditException($"Sheet '{sheet.Name}' has no wire with id {wire.Id}.");
            }
        }

        foreach (var wire in added)
        {
            if (sheet.Objects.ContainsKey(wire.Id))
            {
                throw new EditException($"An object with id {wire.Id} already exists.");
            }
        }

        return sheet.With(shortened).With(added);
    }
}
