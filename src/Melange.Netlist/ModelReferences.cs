using System.Text.RegularExpressions;
using Melange.Library;

namespace Melange.Netlist;

/// <summary>A part and the <c>.model</c> it names.</summary>
public sealed record ModelReference(NetlistElement Element, string Model);

/// <summary>The models the parts of a netlist use, and where they come from.</summary>
public static partial class ModelReferences
{
    /// <summary>
    /// The models that neither a directive nor an imported part defines, so that the simulator has to know them. A
    /// directive in a block counts for the parts of that block.
    /// </summary>
    public static IEnumerable<ModelReference> Missing(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var global = Defined(document.RawDirectives);
        global.UnionWith(ImportedDefinitions(document)
            .Where(d => !d.SpicePrefix.Equals("X", StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => Names(d.ModelText!())));
        return Missing(document.Elements, global)
            .Concat(document.Subcircuits.SelectMany(s => Missing(s.Elements, [.. global, .. Defined(s.RawDirectives)])));
    }

    /// <summary>The texts of the models that imported parts bring along, each once: the project's copy of a part and the part itself can have the same.</summary>
    public static IEnumerable<string> Imported(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return ImportedDefinitions(document).Select(d => d.ModelText!()).Distinct(StringComparer.Ordinal);
    }

    /// <summary>The file of the simulator's library that a part names, without quotes; null when it names none.</summary>
    public static string? FileOf(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Definition.ValueOf(ComponentDefinition.ModelFileParameter, element.Properties)?.Trim('"');
    }

    private static IEnumerable<ModelReference> Missing(IEnumerable<NetlistElement> elements, IEnumerable<string> defined)
    {
        var known = defined.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return elements
            .Where(e => e.Definition.ModelParameter is not null)
            .Select(e => new ModelReference(e, FirstWord(e.Definition.ValueOf(e.Definition.ModelParameter!, e.Properties))))
            .Where(r => r.Model.Length > 0 && !known.Contains(r.Model));
    }

    private static List<ComponentDefinition> ImportedDefinitions(NetlistDocument document) =>
        [.. document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements))
            .Select(e => e.Definition)
            .Where(d => d.ModelText is not null)
            .DistinctBy(d => d.Reference, StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d.Reference, StringComparer.OrdinalIgnoreCase)];

    private static HashSet<string> Defined(IEnumerable<RawDirective> directives) =>
        directives.SelectMany(d => Names(d.Text)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Names(string text) => ModelLine().Matches(text).Select(m => m.Groups[1].Value);

    private static string FirstWord(string? text) => text?.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    [GeneratedRegex(@"^[ \t]*\.model[ \t]+([^\s(]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ModelLine();
}
