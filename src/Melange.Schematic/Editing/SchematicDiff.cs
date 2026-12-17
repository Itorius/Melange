using Melange.Core;

namespace Melange.Schematic.Editing;

public enum ChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>One object that differs between two snapshots.</summary>
public readonly record struct ObjectChange(ObjectId SheetId, ObjectId ObjectId, ChangeKind Kind);

/// <summary>
/// A sheet that was added, removed, or changed in itself (renamed). Changes of the objects on
/// a sheet are reported as <see cref="ObjectChange"/>s, not here.
/// </summary>
public readonly record struct SheetChange(ObjectId SheetId, ChangeKind Kind);

/// <summary>What differs between two snapshots.</summary>
public sealed record SchematicChanges(IReadOnlyList<SheetChange> Sheets, IReadOnlyList<ObjectChange> Objects, bool SheetOrderChanged)
{
    public static SchematicChanges None { get; } = new([], [], false);

    public bool IsEmpty => Sheets.Count == 0 && Objects.Count == 0 && !SheetOrderChanged;
}

/// <summary>
/// Compares two snapshots by <see cref="ObjectId"/>, so views and indexes can update only
/// what changed. Unchanged sheets and objects are shared between snapshots, so this is fast.
/// </summary>
public static class SchematicDiff
{
    public static SchematicChanges Compute(SchematicDocument before, SchematicDocument after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (ReferenceEquals(before, after))
        {
            return SchematicChanges.None;
        }

        var changes = new List<ObjectChange>();
        var sheetChanges = new List<SheetChange>();
        var oldSheets = before.Sheets.ToDictionary(s => s.Id);
        foreach (var sheet in after.Sheets)
        {
            if (!oldSheets.Remove(sheet.Id, out var old))
            {
                sheetChanges.Add(new SheetChange(sheet.Id, ChangeKind.Added));
                changes.AddRange(sheet.Objects.Keys.Select(id => new ObjectChange(sheet.Id, id, ChangeKind.Added)));
                continue;
            }

            if (old.Name != sheet.Name)
            {
                sheetChanges.Add(new SheetChange(sheet.Id, ChangeKind.Changed));
            }

            if (ReferenceEquals(old.Objects, sheet.Objects))
            {
                continue;
            }

            foreach (var (id, item) in sheet.Objects)
            {
                if (!old.Objects.TryGetValue(id, out var oldItem))
                {
                    changes.Add(new ObjectChange(sheet.Id, id, ChangeKind.Added));
                }
                else if (!ReferenceEquals(oldItem, item) && !oldItem.Equals(item))
                {
                    changes.Add(new ObjectChange(sheet.Id, id, ChangeKind.Changed));
                }
            }

            changes.AddRange(old.Objects.Keys.Where(id => !sheet.Objects.ContainsKey(id)).Select(id => new ObjectChange(sheet.Id, id, ChangeKind.Removed)));
        }

        foreach (var removed in oldSheets.Values)
        {
            sheetChanges.Add(new SheetChange(removed.Id, ChangeKind.Removed));
            changes.AddRange(removed.Objects.Keys.Select(id => new ObjectChange(removed.Id, id, ChangeKind.Removed)));
        }

        var kept = before.Sheets.Select(s => s.Id).Intersect(after.Sheets.Select(s => s.Id)).ToHashSet();
        var orderChanged = !before.Sheets.Select(s => s.Id).Where(kept.Contains)
            .SequenceEqual(after.Sheets.Select(s => s.Id).Where(kept.Contains));

        return new SchematicChanges(sheetChanges, changes, orderChanged);
    }
}
