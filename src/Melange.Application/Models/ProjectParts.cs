using Melange.Library;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;

namespace Melange.Application.Models;

/// <summary>
/// Copies imported parts into the project (docs/architecture/03-schematic-model.md, "Parts kept in the project"). Only parts
/// of the user's model files are copied: Melange's own are everywhere, and LTspice's library stays with LTspice.
/// </summary>
public static class ProjectParts
{
    /// <summary>The library heading of the parts that a project has of its own.</summary>
    public const string Category = "Project parts";

    /// <summary>The imported parts on the sheets that the project has no copy of, and that can be copied.</summary>
    public static IReadOnlyList<ComponentRef> NotKept(SchematicDocument document, ISymbolCatalog library)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(library);
        return [.. document.Sheets.SelectMany(s => s.Components)
            .Select(c => c.Definition)
            .Where(IsImported)
            .DistinctBy(d => d.ToString(), StringComparer.OrdinalIgnoreCase)
            .Where(d => !document.Parts.Exists(p => p.Is(d)) && library.Find(d.ToString()) is { } definition && PartFile.CanWrite(definition))];
    }

    /// <summary>A copy of a part as the library has it now; null when the library does not have it, or it cannot be copied.</summary>
    public static ProjectPart? Copy(ComponentRef reference, ISymbolCatalog library)
    {
        ArgumentNullException.ThrowIfNull(library);
        var name = reference.ToString();
        return IsImported(reference) && library.Find(name) is { } definition && PartFile.CanWrite(definition)
            ? new ProjectPart(reference, PartFile.Write(name, definition, library.FindSymbol(name)))
            : null;
    }

    /// <summary>The project's own parts as entries of the library.</summary>
    public static IEnumerable<PartInfo> List(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Parts
            .Select(p => new PartInfo(p.Reference.Source, p.Reference.Name, BlockCatalog.Read(p)?.Definition.Description ?? "", Category))
            .Concat(CodeBlockParts.All(document.Code).Select(b => new PartInfo(ComponentRef.CodeSource, b.Definition.Name, b.Definition.Description, Category)))
            .OrderBy(p => p.ShortName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether a part was made in this project, and is in no library.</summary>
    public static bool IsOwn(ComponentRef reference) => string.Equals(reference.Source, PartDraft.SourceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>How many of a part are on the sheets.</summary>
    public static int CountOf(SchematicDocument document, ComponentRef reference)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Sheets.Sum(s => s.Components.Count(c => string.Equals(c.Definition.ToString(), reference.ToString(), StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The subcircuits and Verilog-A modules that the project has, each with what has it; without those of one part.</summary>
    public static IReadOnlyDictionary<string, string> ModelNames(SchematicDocument document, ComponentRef? except)
    {
        ArgumentNullException.ThrowIfNull(document);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in document.Models.Where(m => m.IsSubcircuit))
        {
            names.TryAdd(model.Name, "the project's models");
        }

        foreach (var part in document.Parts.Where(p => except is not { } reference || !p.Is(reference)))
        {
            var definition = BlockCatalog.Read(part)?.Definition;
            IEnumerable<string> own = definition?.VerilogA is { } verilog ? [verilog.Module]
                : definition?.ModelText is { } text ? ProjectModel.Read(text(), out _).Where(m => m.IsSubcircuit).Select(m => m.Name) : [];
            foreach (var name in own)
            {
                names.TryAdd(name, $"the part {part.Reference.Name}");
            }
        }

        return names;
    }

    private static bool IsImported(ComponentRef reference) => string.Equals(reference.Source, ImportedModels.SourceId, StringComparison.OrdinalIgnoreCase);
}
