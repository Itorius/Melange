using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Melange.Core;

namespace Melange.Schematic.Editing;

/// <summary>Couples inductors of a sheet, changes a coupling or removes it.</summary>
/// <param name="SheetId">The sheet.</param>
/// <param name="Id">The coupling; a new id adds one.</param>
/// <param name="Coupling">What it becomes; null removes it.</param>
public sealed record SetCoupling(ObjectId SheetId, ObjectId Id, InductorCoupling? Coupling) : SchematicEdit
{
    public override string Label => Coupling is null ? "Remove coupling" : $"Set coupling {Coupling.Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UpdateSheet(SheetId, sheet =>
        {
            var index = sheet.Couplings.FindIndex(c => c.Id == Id);
            if (Coupling is null)
            {
                return index < 0 ? throw new EditException($"Sheet {sheet.Name} has no such coupling.") : sheet with { Couplings = sheet.Couplings.RemoveAt(index) };
            }

            if (Problem(sheet, Coupling) is { } problem)
            {
                throw new EditException(problem);
            }

            return index < 0 ? sheet with { Couplings = sheet.Couplings.Add(Coupling) }
                : sheet.Couplings[index] == Coupling ? sheet
                : sheet with { Couplings = sheet.Couplings.SetItem(index, Coupling) };
        });
    }

    /// <summary>Why a sheet cannot have the coupling, next to its others; null when it can.</summary>
    public static string? Problem(Sheet sheet, InductorCoupling coupling)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(coupling);
        if (coupling.Problem is { } problem)
        {
            return problem;
        }

        if (coupling.Inductors.Any(id => sheet.Find(id) is not ComponentInstance))
        {
            return $"Coupled inductors must all be on sheet {sheet.Name}.";
        }

        foreach (var other in sheet.Couplings.Where(c => c.Id != coupling.Id))
        {
            if (string.Equals(other.Name, coupling.Name, StringComparison.OrdinalIgnoreCase))
            {
                return $"Sheet {sheet.Name} already has a coupling {other.Name}.";
            }

            if (other.Overlaps(coupling))
            {
                var twice = coupling.Inductors.Intersect(other.Inductors).Take(2).Select(id => sheet.Get<ComponentInstance>(id).Designator);
                return $"{string.Join(" and ", twice)} are already coupled, by {other.Name}.";
            }
        }

        return null;
    }

    /// <summary>The first <c>K</c>N that no coupling of the document has.</summary>
    public static string NextName(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Designators.Next(InductorCoupling.Prefix, document.Sheets.SelectMany(s => s.Couplings).Select(c => c.Name));
    }

    public override bool TryMerge(IEdit<SchematicDocument> next, [NotNullWhen(true)] out IEdit<SchematicDocument>? merged)
    {
        // Typing another coefficient only; other inductors are a step of their own.
        merged = next is SetCoupling { Coupling: { } changed } set && set.SheetId == SheetId && set.Id == Id && Coupling is not null &&
                 changed with { Coefficient = Coupling.Coefficient } == Coupling
            ? set
            : null;
        return merged is not null;
    }
}

/// <summary>Adds the couplings of copied inductors. One whose name is taken gets the next free one.</summary>
public sealed record AddCouplings(ObjectId SheetId, ImmutableArray<InductorCoupling> Couplings) : SchematicEdit
{
    public override string Label => $"Add {Count(Couplings, "coupling")}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var coupling in Couplings)
        {
            var isTaken = document.Sheets.Exists(s => s.Couplings.Exists(c => string.Equals(c.Name, coupling.Name, StringComparison.OrdinalIgnoreCase)));
            document = new SetCoupling(SheetId, coupling.Id, isTaken ? coupling with { Name = SetCoupling.NextName(document) } : coupling).Apply(document);
        }

        return document;
    }
}
