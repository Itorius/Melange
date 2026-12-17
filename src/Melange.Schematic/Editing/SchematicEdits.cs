using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Schematic.Editing;

/// <summary>An edit of a <see cref="SchematicDocument"/>.</summary>
public abstract record SchematicEdit : IEdit<SchematicDocument>
{
    public abstract string Label { get; }

    public abstract SchematicDocument Apply(SchematicDocument document);

    public virtual bool TryMerge(IEdit<SchematicDocument> next, [NotNullWhen(true)] out IEdit<SchematicDocument>? merged)
    {
        merged = null;
        return false;
    }

    private protected static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";
}

/// <summary>Adds a new sheet.</summary>
public sealed record AddSheet(Sheet Sheet) : SchematicEdit
{
    public override string Label => $"Add sheet {Sheet.Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Sheet.Objects.IsEmpty)
        {
            throw new EditException("Add objects to a new sheet with AddObjects.");
        }

        return document.AddSheet(Sheet);
    }
}

/// <summary>Adds components, wires, labels or other objects to a sheet.</summary>
public sealed record AddObjects(ObjectId SheetId, ImmutableArray<SheetObject> Objects) : SchematicEdit
{
    public override string Label => Objects.Length == 1 ? $"Add {Objects[0].Describe()}" : $"Add {Count(Objects.Length, "item")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (Objects.IsDefaultOrEmpty)
        {
            throw new EditException("Nothing to add.");
        }

        var ids = new HashSet<ObjectId>();
        foreach (var item in Objects)
        {
            if (item.Id.IsEmpty)
            {
                throw new EditException($"The {item.Describe()} has no id.");
            }

            if (!ids.Add(item.Id) || document.FindSheetOf(item.Id) is not null)
            {
                throw new EditException($"An object with id {item.Id} already exists.");
            }
        }

        return document.UpdateSheet(SheetId, sheet => sheet.With(Objects));
    }
}

/// <summary>Removes objects from a sheet.</summary>
public sealed record RemoveObjects(ObjectId SheetId, ImmutableArray<ObjectId> Ids) : SchematicEdit
{
    public override string Label => $"Delete {Count(Ids.Length, "item")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, sheet =>
        {
            RequireAll(sheet, Ids);
            return sheet.Without(Ids);
        });
    }

    internal static void RequireAll(Sheet sheet, ImmutableArray<ObjectId> ids)
    {
        if (ids.IsDefaultOrEmpty)
        {
            throw new EditException("No objects were given.");
        }

        foreach (var id in ids)
        {
            if (!sheet.Objects.ContainsKey(id))
            {
                throw new EditException($"Sheet '{sheet.Name}' has no object with id {id}.");
            }
        }
    }
}

/// <summary>Moves objects by an offset. Consecutive moves of the same objects merge, so a drag is one undo step.</summary>
public sealed record MoveObjects(ObjectId SheetId, ImmutableArray<ObjectId> Ids, GridPoint Delta) : SchematicEdit
{
    public override string Label => $"Move {Count(Ids.Length, "item")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, sheet =>
        {
            RemoveObjects.RequireAll(sheet, Ids);
            return Delta == GridPoint.Origin ? sheet : sheet.With(Ids.Distinct().Select(id => sheet.Objects[id].Translate(Delta)));
        });
    }

    public override bool TryMerge(IEdit<SchematicDocument> next, [NotNullWhen(true)] out IEdit<SchematicDocument>? merged)
    {
        merged = next is MoveObjects move && move.SheetId == SheetId && move.Ids.ToHashSet().SetEquals(Ids)
            ? this with { Delta = Delta + move.Delta }
            : null;
        return merged is not null;
    }
}

/// <summary>Sets a component parameter, or removes it when <see cref="Value"/> is null. Typing into one field merges.</summary>
public sealed record SetProperty(ObjectId SheetId, ObjectId ComponentId, string Name, string? Value) : SchematicEdit
{
    public override string Label => $"Set {Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        return document.UpdateSheet(SheetId, sheet =>
        {
            var component = sheet.Get<ComponentInstance>(ComponentId);
            var properties = Value is null ? component.Properties.Remove(Name) : component.Properties.Set(Name, Value);
            return ReferenceEquals(properties, component.Properties) ? sheet : sheet.With(component with { Properties = properties });
        });
    }

    public override bool TryMerge(IEdit<SchematicDocument> next, [NotNullWhen(true)] out IEdit<SchematicDocument>? merged)
    {
        merged = next is SetProperty set && set.SheetId == SheetId && set.ComponentId == ComponentId &&
                 string.Equals(set.Name, Name, StringComparison.OrdinalIgnoreCase)
            ? set
            : null;
        return merged is not null;
    }
}

/// <summary>Renames a component (<c>R1</c> to <c>Rload</c>).</summary>
public sealed record SetDesignator(ObjectId SheetId, ObjectId ComponentId, string Designator) : SchematicEdit
{
    public override string Label => $"Rename to {Designator}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(Designator);
        return document.UpdateSheet(SheetId, sheet => sheet.With(sheet.Get<ComponentInstance>(ComponentId) with { Designator = Designator }));
    }
}

/// <summary>Rotates or mirrors components in place: their orientation is followed by <see cref="Change"/>.</summary>
public sealed record ReorientComponents(ObjectId SheetId, ImmutableArray<ObjectId> Ids, Orientation Change) : SchematicEdit
{
    public override string Label => Change.Mirrored ? $"Mirror {Count(Ids.Length, "item")}" : $"Rotate {Count(Ids.Length, "item")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, sheet =>
        {
            RemoveObjects.RequireAll(sheet, Ids);
            return sheet.With(Ids.Distinct().Select(id => sheet.Get<ComponentInstance>(id)).Select(c => c with { Orientation = c.Orientation.Then(Change) }));
        });
    }
}

/// <summary>Several edits applied as one undo step, such as a paste or an agent's batch.</summary>
public sealed record CompositeEdit(string Label, ImmutableArray<SchematicEdit> Edits) : SchematicEdit
{
    public override string Label { get; } = Label;

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Edits.IsDefault ? document : Edits.Aggregate(document, (doc, edit) => edit.Apply(doc));
    }
}
