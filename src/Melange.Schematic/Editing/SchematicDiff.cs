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
/// Compares two snapshots by <see cref="ObjectId"/>, so views and indexes can update only
/// what changed. Unchanged sheets and objects are shared between snapshots, so this is fast.
/// </summary>
public static class SchematicDiff
{
    public static IReadOnlyList<ObjectChange> Compute(SchematicDocument before, SchematicDocument after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changes = new List<ObjectChange>();
        if (ReferenceEquals(before, after))
        {
            return changes;
        }

        var oldSheets = before.Sheets.ToDictionary(s => s.Id);
        foreach (var sheet in after.Sheets)
        {
            if (!oldSheets.Remove(sheet.Id, out var old))
            {
                changes.AddRange(sheet.Objects.Keys.Select(id => new ObjectChange(sheet.Id, id, ChangeKind.Added)));
                continue;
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
            changes.AddRange(removed.Objects.Keys.Select(id => new ObjectChange(removed.Id, id, ChangeKind.Removed)));
        }

        return changes;
    }
}
