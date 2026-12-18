using Melange.Library.Basic;

namespace Melange.Library;

/// <summary>Finds component definitions by reference (<c>source:name</c>).</summary>
public interface IComponentCatalog
{
    ComponentDefinition? Find(string reference);
}

/// <summary>A catalog that also has the symbols of its components, for drawing them.</summary>
public interface ISymbolCatalog : IComponentCatalog
{
    Symbols.SymbolDefinition? FindSymbol(string reference);
}

/// <summary>A catalog over a fixed set of definitions, such as <see cref="BasicLibrary"/>.</summary>
public sealed class ComponentCatalog : IComponentCatalog
{
    private readonly Dictionary<string, ComponentDefinition> _byReference = new(StringComparer.OrdinalIgnoreCase);

    public ComponentCatalog(IEnumerable<ComponentDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        foreach (var definition in definitions)
        {
            if (!_byReference.TryAdd(definition.Reference, definition))
            {
                throw new ArgumentException($"The catalog has two definitions of {definition.Reference} (references ignore case).", nameof(definitions));
            }
        }
    }

    /// <summary>The built-in <c>melange-basic</c> definitions.</summary>
    public static ComponentCatalog Basic { get; } = new(BasicLibrary.All);

    public ComponentDefinition? Find(string reference) => _byReference.GetValueOrDefault(reference);
}
