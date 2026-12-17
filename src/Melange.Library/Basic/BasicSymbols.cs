using System.Collections.Frozen;
using Melange.Library.Symbols;

namespace Melange.Library.Basic;

/// <summary>
/// The symbols of <c>melange-basic</c>, one per <see cref="BasicLibrary"/> definition and with
/// the same name. They are <c>.msym</c> files embedded in this assembly, drawn for Melange and
/// MIT-licensed like the rest of it.
/// </summary>
public static class BasicSymbols
{
    private const string ResourcePrefix = "Melange.Library.Basic.Symbols.";

    private static readonly Lazy<FrozenDictionary<string, SymbolDefinition>> Symbols = new(Load);

    public static IReadOnlyCollection<SymbolDefinition> All => Symbols.Value.Values;

    public static SymbolDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Symbols.Value.GetValueOrDefault(name);
    }

    /// <summary>The <c>.msym</c> text of a symbol as embedded, or null when there is none.</summary>
    public static string? ReadText(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        using var stream = typeof(BasicSymbols).Assembly.GetManifestResourceStream(ResourcePrefix + name + SymbolFile.Extension);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static FrozenDictionary<string, SymbolDefinition> Load()
    {
        var assembly = typeof(BasicSymbols).Assembly;
        var symbols = new Dictionary<string, SymbolDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(SymbolFile.Extension, StringComparison.Ordinal)))
        {
            var name = resource[ResourcePrefix.Length..^SymbolFile.Extension.Length];
            var result = SymbolFile.Read(ReadText(name)!, BasicLibrary.SourceId, resource);

            // The files ship inside this assembly and are checked by tests, so a bad one is a bug.
            var symbol = result.Symbol ?? throw new InvalidOperationException($"Embedded symbol {resource} is invalid: {string.Join("; ", result.Diagnostics)}");
            if (!string.Equals(symbol.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Embedded symbol {resource} is named '{symbol.Name}'.");
            }

            symbols.Add(name, symbol);
        }

        return symbols.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
