using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Hierarchy;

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

    private protected static string Count<T>(ImmutableArray<T> items, string what)
    {
        var count = items.IsDefault ? 0 : items.Length;
        return count == 1 ? $"1 {what}" : $"{count} {what}s";
    }

    /// <summary>
    /// Rejects a designator that is empty or already used by another component on the sheet (SPICE names ignore case).
    /// Another sheet may use it, because that sheet can be a block with names of its own; the checks report top-level
    /// sheets that share one.
    /// </summary>
    private protected static void RequireFreeDesignator(Sheet sheet, string? designator, ObjectId self)
    {
        if (string.IsNullOrWhiteSpace(designator) || designator.Any(char.IsWhiteSpace))
        {
            throw new EditException($"'{designator}' is not a valid designator; it must not be empty or contain spaces.");
        }

        var clash = sheet.Components.FirstOrDefault(c => c.Id != self && string.Equals(c.Designator, designator, StringComparison.OrdinalIgnoreCase));
        if (clash is not null)
        {
            throw new EditException($"The designator {designator} is already used by {clash.Designator}.");
        }
    }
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

/// <summary>Removes a sheet with everything on it. The last sheet, and one that blocks still use, stay.</summary>
public sealed record RemoveSheet(ObjectId SheetId, string Name) : SchematicEdit
{
    public override string Label => $"Delete sheet {Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sheet = document.GetSheet(SheetId);
        if (document.Sheets.Count == 1)
        {
            throw new EditException("A project needs at least one sheet.");
        }

        var user = document.Sheets.Where(s => s.Id != SheetId)
            .SelectMany(s => s.Components.Where(c => c.Definition.SheetId == SheetId).Select(c => (Sheet: s, Block: c)))
            .FirstOrDefault();
        if (user.Block is not null)
        {
            throw new EditException($"Sheet {sheet.Name} is used by {user.Block.Designator} on {user.Sheet.Name}; delete that block first.");
        }

        return document with { Sheets = document.Sheets.Remove(sheet) };
    }
}

/// <summary>Renames a sheet.</summary>
public sealed record RenameSheet(ObjectId SheetId, string Name) : SchematicEdit
{
    public override string Label => $"Rename sheet to {Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsControl))
        {
            throw new EditException("A sheet needs a name.");
        }

        if (document.Sheets.Exists(s => s.Id != SheetId && string.Equals(s.Name, Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new EditException($"There is already a sheet named {Name}.");
        }

        return document.UpdateSheet(SheetId, sheet => sheet.Name == Name ? sheet : sheet with { Name = Name });
    }
}

/// <summary>
/// Changes a port's name and direction. A new direction moves the pin to the side it belongs on, unless
/// something is already connected to it on a sheet that uses this one as a block.
/// </summary>
public sealed record SetPort(ObjectId SheetId, ObjectId PortId, string Name, PortDirection Direction) : SchematicEdit
{
    public override string Label => $"Change port {Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsWhiteSpace))
        {
            throw new EditException($"'{Name}' is not a valid port name; it must not be empty or contain spaces.");
        }

        var port = document.GetSheet(SheetId).Get<Port>(PortId);
        if (port.Name == Name && port.Direction == Direction)
        {
            return document;
        }

        var moves = port.Direction != Direction && (port.Pin is not { } pin || !IsConnected(document, pin));
        return document.UpdateSheet(SheetId, sheet =>
            BlockPins.Store(sheet.With(port with { Name = Name, Direction = Direction, Pin = moves ? null : port.Pin })));
    }

    private bool IsConnected(SchematicDocument document, GridPoint pin)
    {
        foreach (var sheet in document.Sheets)
        {
            foreach (var block in sheet.Components.Where(c => c.Definition.SheetId == SheetId))
            {
                var point = block.Position + block.Orientation.Apply(pin);
                if (sheet.Wires.Any(w => w.Segment.Contains(point)) || sheet.Labels.Any(l => l.Anchor == point) || sheet.Ports.Any(p => p.Anchor == point))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Changes a net label's name and how it lies at its anchor. Other labels with the old name keep it.</summary>
public sealed record SetLabel(ObjectId SheetId, ObjectId LabelId, string Name, LabelOrigin Origin, bool Vertical) : SchematicEdit
{
    public override string Label => $"Change label {Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsWhiteSpace))
        {
            throw new EditException($"'{Name}' is not a valid net name; it must not be empty or contain spaces.");
        }

        return document.UpdateSheet(SheetId, sheet =>
        {
            var label = sheet.Get<NetLabel>(LabelId);
            var changed = label with { Name = Name, Origin = Origin, Vertical = Vertical };
            return changed == label ? sheet : sheet.With(changed);
        });
    }
}

/// <summary>Changes which nets a bus tap takes off the bus; null leaves it to the label of its wire.</summary>
public sealed record SetBusTap(ObjectId SheetId, ObjectId TapId, string? Nets) : SchematicEdit
{
    public override string Label => $"Change bus tap {Nets}".TrimEnd();

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (Nets is not null && !BusName.TryParseRange(Nets, out _, out _))
        {
            throw new EditException($"'{Nets}' is not a net of a bus. Write its number, such as 3, or 7:4 for several.");
        }

        return document.UpdateSheet(SheetId, sheet => sheet.Get<BusTap>(TapId) is var tap && tap.Nets == Nets ? sheet : sheet.With(tap with { Nets = Nets }));
    }
}

/// <summary>
/// Gives the net of a label or port another name. With <paramref name="Everywhere"/> the other labels and ports that
/// are joined to it by that name get the new one too, so nothing comes apart; without, they keep the old one. When a bus
/// gets another name before the brackets, its nets that are labelled by themselves, such as <c>D[3]</c>, are among them.
/// </summary>
public sealed record RenameNet(ObjectId SheetId, ObjectId Id, string Name, bool Everywhere = true) : SchematicEdit
{
    public override string Label => $"Rename net to {Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var others = Everywhere ? Namesakes(document, SheetId, Id) : [];
        var old = NameOf(document.GetSheet(SheetId).Get<SheetObject>(Id));
        return others.Aggregate(Rename(document, (SheetId, Id), Name), (doc, at) => Rename(doc, at, NewNameOf(NameOf(doc.GetSheet(at.SheetId).Get<SheetObject>(at.Id))!, old)));
    }

    /// <summary>The name for another label: the new one, or for a part of the bus the same part of the new one.</summary>
    private string NewNameOf(string other, string? old)
    {
        if (string.Equals(other, old, StringComparison.OrdinalIgnoreCase) || !BusName.TryParse(Name, out var bus))
        {
            return string.Equals(other, old, StringComparison.OrdinalIgnoreCase) ? Name : other;
        }

        return BusName.TryParse(other, out var part) ? (part with { Base = bus.Base }).ToString()
            : BusName.TryParseNet(other, out _, out var number) ? BusName.NetOf(bus.Base, number) : other;
    }

    /// <summary>Whether a label with the name <paramref name="other"/> is joined to one with <paramref name="name"/>: it is the same, or names nets of the same bus.</summary>
    private static bool IsJoined(string name, string? other)
    {
        if (string.Equals(name, other, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!BusName.TryParse(name, out var bus))
        {
            return false;
        }

        return BusName.TryParse(other, out var part) ? Same(part.Base) && (Has(part.First) || Has(part.Last) || part.PlaceOf(bus.First) is not null)
            : BusName.TryParseNet(other, out var of, out var number) && Same(of) && Has(number);

        bool Same(string text) => string.Equals(text, bus.Base, StringComparison.OrdinalIgnoreCase);
        bool Has(int number) => bus.PlaceOf(number) is not null;
    }

    /// <summary>The other labels and ports with the same name that are one net with this one because of it, and for a bus those of its nets.</summary>
    public static ImmutableArray<(ObjectId SheetId, ObjectId Id)> Namesakes(SchematicDocument document, ObjectId sheetId, ObjectId id)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.FindSheet(sheetId)?.Find(id) is not { } item || NameOf(item) is not { } name)
        {
            return [];
        }

        // Global labels reach every sheet; local ones and ports only their own.
        var isGlobal = IsGlobal(item);
        return
        [
            .. document.Sheets.Where(s => isGlobal || s.Id == sheetId)
                .SelectMany(s => s.Objects.Values.Where(o => o.Id != id && IsGlobal(o) == isGlobal && IsJoined(name, NameOf(o))).Select(o => (s.Id, o.Id)))
                .OrderBy(o => o.Item2),
        ];

        static bool IsGlobal(SheetObject item) => item is NetLabel { Scope: LabelScope.Global };
    }

    private static string? NameOf(SheetObject item) => item switch
    {
        NetLabel label => label.Name,
        Port port => port.Name,
        _ => null,
    };

    private static SchematicDocument Rename(SchematicDocument document, (ObjectId SheetId, ObjectId Id) at, string name) => document.GetSheet(at.SheetId).Get<SheetObject>(at.Id) switch
    {
        NetLabel label => new SetLabel(at.SheetId, at.Id, name, label.Origin, label.Vertical).Apply(document),
        Port port => new SetPort(at.SheetId, at.Id, name, port.Direction).Apply(document),
        _ => throw new EditException("Only a net label or a port can name a net."),
    };
}

/// <summary>Adds components, wires, labels or other objects to a sheet.</summary>
public sealed record AddObjects(ObjectId SheetId, ImmutableArray<SheetObject> Objects) : SchematicEdit
{
    public override string Label => !Objects.IsDefault && Objects.Length == 1 ? $"Add {Objects[0].Describe()}" : $"Add {Count(Objects, "item")}";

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
            if (item is null)
            {
                throw new EditException("Cannot add a null object.");
            }

            if (item.Id.IsEmpty)
            {
                throw new EditException($"The {item.Describe()} has no id.");
            }

            if (!ids.Add(item.Id) || document.FindSheetOf(item.Id) is not null)
            {
                throw new EditException($"An object with id {item.Id} already exists.");
            }
        }

        var result = document.UpdateSheet(SheetId, sheet => sheet.With(Objects));
        foreach (var component in Objects.OfType<ComponentInstance>())
        {
            RequireFreeDesignator(result.GetSheet(SheetId), component.Designator, component.Id);
            if (component.Definition.SheetId is { } target && SheetHierarchy.WouldRecurse(document, target, SheetId))
            {
                throw new EditException($"Sheet {document.FindSheet(target)?.Name} cannot contain itself.");
            }
        }

        return Objects.Any(o => o is Port) ? result.UpdateSheet(SheetId, BlockPins.Store) : result;
    }
}

/// <summary>Removes objects from a sheet.</summary>
public sealed record RemoveObjects(ObjectId SheetId, ImmutableArray<ObjectId> Ids) : SchematicEdit
{
    public override string Label => $"Delete {Count(Ids, "item")}";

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
    public override string Label => $"Move {Count(Ids, "item")}";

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
        merged = next is MoveObjects move && move.SheetId == SheetId && !Ids.IsDefault && !move.Ids.IsDefault && move.Ids.ToHashSet().SetEquals(Ids)
            ? this with { Delta = Delta + move.Delta }
            : null;
        return merged is not null;
    }
}

/// <summary>Sets a component parameter, or removes it when <see cref="Value"/> is null. Typing into one field merges.</summary>
public sealed record SetProperty(ObjectId SheetId, ObjectId ComponentId, string Name, string? Value) : SchematicEdit
{
    /// <summary>What to call the property in <see cref="Label"/>; its name when null.</summary>
    public string? NameInText { get; init; }

    public override string Label => $"Set {NameInText ?? Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new EditException("A property needs a name.");
        }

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
        RequireFreeDesignator(document.GetSheet(SheetId), Designator, ComponentId);
        return document.UpdateSheet(SheetId, sheet =>
        {
            var component = sheet.Get<ComponentInstance>(ComponentId);
            return component.Designator == Designator ? sheet : sheet.With(component with { Designator = Designator });
        });
    }
}

/// <summary>Rotates or mirrors components in place: their orientation is followed by <see cref="Change"/>.</summary>
public sealed record ReorientComponents(ObjectId SheetId, ImmutableArray<ObjectId> Ids, Orientation Change) : SchematicEdit
{
    public override string Label => Change.Mirrored ? $"Mirror {Count(Ids, "item")}" : $"Rotate {Count(Ids, "item")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, sheet =>
        {
            RemoveObjects.RequireAll(sheet, Ids);
            if (Change == Orientation.R0)
            {
                return sheet;
            }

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
