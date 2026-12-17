using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic;

/// <summary>
/// An immutable snapshot of a project's schematic: its sheets in order. Edits produce new
/// snapshots that share everything they did not change, so keeping old ones for undo and
/// handing them to background work is cheap and safe. Two documents are equal when their
/// sheets are equal and in the same order.
/// </summary>
public sealed record SchematicDocument
{
    public static SchematicDocument Empty { get; } = new();

    public ImmutableList<Sheet> Sheets { get; init; } = [];

    public bool Equals(SchematicDocument? other) =>
        other is not null && (ReferenceEquals(this, other) || ReferenceEquals(Sheets, other.Sheets) || Sheets.SequenceEqual(other.Sheets));

    public override int GetHashCode() => Sheets.Count;

    public Sheet? FindSheet(ObjectId id) => Sheets.Find(s => s.Id == id);

    public Sheet GetSheet(ObjectId id) => FindSheet(id) ?? throw new EditException($"There is no sheet with id {id}.");

    /// <summary>The sheet holding <paramref name="objectId"/>, or null.</summary>
    public Sheet? FindSheetOf(ObjectId objectId) => Sheets.Find(s => s.Objects.ContainsKey(objectId));

    public SchematicDocument AddSheet(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (FindSheet(sheet.Id) is not null)
        {
            throw new EditException($"A sheet with id {sheet.Id} already exists.");
        }

        return this with { Sheets = Sheets.Add(sheet) };
    }

    public SchematicDocument ReplaceSheet(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var index = Sheets.FindIndex(s => s.Id == sheet.Id);
        if (index < 0)
        {
            throw new EditException($"There is no sheet with id {sheet.Id}.");
        }

        return ReferenceEquals(Sheets[index], sheet) ? this : this with { Sheets = Sheets.SetItem(index, sheet) };
    }

    public SchematicDocument UpdateSheet(ObjectId sheetId, Func<Sheet, Sheet> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return ReplaceSheet(update(GetSheet(sheetId)));
    }
}

/// <summary>An edit that cannot be applied to the current snapshot (unknown id, duplicate id, ...).</summary>
public sealed class EditException : InvalidOperationException
{
    public EditException()
    {
    }

    public EditException(string message)
        : base(message)
    {
    }

    public EditException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
