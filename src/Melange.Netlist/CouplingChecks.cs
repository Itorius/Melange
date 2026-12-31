using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Schematic;

namespace Melange.Netlist;

/// <summary>Finds couplings that cannot work: with a part that is gone or is no inductor, or between inductors that are coupled already.</summary>
public static class CouplingChecks
{
    private const string InductorPrefix = "L";

    public static bool IsInductor(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.SpicePrefix.Equals(InductorPrefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsInductor(NetlistElement element) => IsInductor(element.Definition);

    /// <summary>Whether a part is an inductor, also one that is so by its own SPICE prefix.</summary>
    public static bool IsInductor(ComponentInstance component, IComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.Find(component.Definition.ToString())?.For(component.Properties) is { } definition && IsInductor(definition);
    }

    public static IEnumerable<Diagnostic> Run(SchematicDocument document, IComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);
        foreach (var sheet in document.Sheets)
        {
            foreach (var coupling in sheet.Couplings)
            {
                var parts = coupling.Inductors.Select(sheet.Find).OfType<ComponentInstance>().ToList();

                // A part that is in no library has a problem of its own.
                var others = parts.Where(p => catalog.Find(p.Definition.ToString()) is not null && !IsInductor(p, catalog)).ToList();
                var problem =
                    parts.Count < coupling.Inductors.Length ? $"{coupling.Name} couples an inductor that is not on sheet {sheet.Name}." :
                    others.Count > 0 ? $"{coupling.Name} couples {string.Join(" and ", others.Select(o => o.Designator))}, which {(others.Count == 1 ? "is no inductor" : "are no inductors")}." :
                    SetCouplingProblem(sheet, coupling);
                if (problem is not null)
                {
                    yield return Diagnostic.Error(NetlistCodes.Coupling, problem).For(parts.Count == 0 ? [coupling.Id] : [.. parts.Select(p => p.Id)]);
                }
            }
        }
    }

    private static string? SetCouplingProblem(Sheet sheet, InductorCoupling coupling) => Schematic.Editing.SetCoupling.Problem(sheet, coupling);
}
