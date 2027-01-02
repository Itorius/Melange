using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic;

/// <summary>
/// An immutable snapshot of a project's schematic: its sheets in order, and the models and parts it has of its own. Edits produce new
/// snapshots that share everything they did not change, so keeping old ones for undo and
/// handing them to background work is cheap and safe. Two documents are equal when their
/// sheets, models, parts and code are equal and in the same order.
/// </summary>
public sealed record SchematicDocument
{
    public static SchematicDocument Empty { get; } = new();

    public ImmutableList<Sheet> Sheets { get; init; } = [];

    /// <summary>The project's own library of models, which every sheet can use; no two of a kind have the same name (ignoring case).</summary>
    public ImmutableList<ProjectModel> Models { get; init; } = [];

    /// <summary>The project's own copies of library parts; no two have the same reference (ignoring case).</summary>
    public ImmutableList<ProjectPart> Parts { get; init; } = [];

    /// <summary>The project's source files for code blocks, as its folder has them: they are changed there, and no undo step changes them.</summary>
    public ImmutableList<CodeFile> Code { get; init; } = [];

    public bool Equals(SchematicDocument? other) =>
        other is not null &&
        (ReferenceEquals(this, other) ||
         ((ReferenceEquals(Sheets, other.Sheets) || Sheets.SequenceEqual(other.Sheets)) &&
          (ReferenceEquals(Models, other.Models) || Models.SequenceEqual(other.Models)) &&
          (ReferenceEquals(Parts, other.Parts) || Parts.SequenceEqual(other.Parts)) &&
          (ReferenceEquals(Code, other.Code) || Code.SequenceEqual(other.Code))));

    public override int GetHashCode() => Sheets.Count;

    public Sheet? FindSheet(ObjectId id) => Sheets.Find(s => s.Id == id);

    public Sheet GetSheet(ObjectId id) => FindSheet(id) ?? throw new EditException($"There is no sheet with id {id}.");

    /// <summary>The sheet holding <paramref name="objectId"/>, or null.</summary>
    public Sheet? FindSheetOf(ObjectId objectId) => Sheets.Find(s => s.Objects.ContainsKey(objectId));

    /// <summary>The sheet that has the parameter <paramref name="id"/> stands for, or null.</summary>
    public Sheet? FindSheetOfParameter(ObjectId id) => Sheets.Find(s => s.Parameters.Exists(p => p.IdOn(s.Id) == id));

    /// <summary>The sheet that has the coupling <paramref name="id"/>, or null.</summary>
    public Sheet? FindSheetOfCoupling(ObjectId id) => Sheets.Find(s => s.Couplings.Exists(c => c.Id == id));

    /// <summary>What the id of a parameter, coupling or model stands for, such as <c>parameter R of Main</c>; null for another id.</summary>
    public string? DescribeDefinition(ObjectId id) =>
        FindSheetOfParameter(id) is { } sheet ? $"parameter {sheet.Parameters.Find(p => p.IdOn(sheet.Id) == id)!.Name} of {sheet.Name}"
        : FindSheetOfCoupling(id) is { } on ? $"coupling {on.Couplings.Find(c => c.Id == id)!.Name} of {on.Name}"
        : Models.Find(m => m.Id == id) is { } model ? $"{(model.IsSubcircuit ? "subcircuit" : "model")} {model.Name}"
        : null;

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
