using Melange.Library.Symbols;

namespace Melange.Library.Sources;

/// <summary>
/// A part a library offers: enough to list and search it without loading its symbol or
/// definition. Two sources may offer parts with the same name; their references differ.
/// </summary>
/// <param name="Source">The id of the library source, such as <c>melange-basic</c>.</param>
/// <param name="Name">The part name within the source.</param>
/// <param name="Description">A short description for the library pane.</param>
/// <param name="Category">A <c>/</c>-separated group, such as <c>Passives</c> (see <see cref="PartCategories"/>) or <c>Opamps/ADI</c>; empty for none.</param>
public sealed record PartInfo(string Source, string Name, string Description = "", string Category = "")
{
    /// <summary><c>source:name</c>, the form a schematic stores.</summary>
    public string Reference => $"{Source}:{Name}";

    /// <summary>The name without its folders: <c>LT1001</c> for <c>Opamps/LT1001</c>.</summary>
    public string ShortName => Name[(Name.LastIndexOf('/') + 1)..];
}

/// <summary>
/// A place parts come from: the built-in <c>melange-basic</c> library, the user's LTspice
/// installation, imported model files (docs/architecture/03-schematic-model.md, "Component library
/// sources"). Listing can be slow, so it is asynchronous and arrives in batches; a part's
/// definition and symbol are loaded when it is used.
/// </summary>
public interface ILibrarySource
{
    /// <summary>The source id used in references, such as <c>melange-basic</c> or <c>ltspice</c>.</summary>
    string Id { get; }

    /// <summary>The name shown as the part's badge in the library pane.</summary>
    string DisplayName { get; }

    /// <summary>
    /// Parts known without any I/O, listed as soon as the source is added to a catalog; null
    /// when every part comes from <see cref="ScanAsync"/>.
    /// </summary>
    IReadOnlyList<PartInfo>? ImmediateParts { get; }

    /// <summary>
    /// Lists the parts not in <see cref="ImmediateParts"/>, in batches. Runs on a background
    /// thread; problems with single files are reported, not thrown.
    /// </summary>
    IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync(CancellationToken cancellationToken);

    /// <summary>The definition of a part of this source, or null when it cannot be loaded.</summary>
    ComponentDefinition? LoadDefinition(string name);

    /// <summary>The symbol of a part of this source, or null when it cannot be loaded.</summary>
    SymbolDefinition? LoadSymbol(string name);
}
