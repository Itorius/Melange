using System.Text.RegularExpressions;
using Melange.Library;
using Melange.Netlist;

namespace Melange.Simulators.LTspice;

/// <summary>
/// The lines that load the models a circuit uses, which LTspice's own netlister adds too: the default models
/// (<c>.model D D</c>), the standard component databases (<c>.lib standard.dio</c>), and the files the symbols name
/// (<c>.lib LTC.lib</c>). LTspice finds them in its own library by name. Imported parts bring the text of their models.
/// </summary>
internal static partial class LTspiceModels
{
    private static readonly (string Prefix, string File, string[] Defaults)[] Devices =
    [
        ("D", "standard.dio", ["D"]),
        ("Q", "standard.bjt", ["NPN", "PNP"]),
        ("M", "standard.mos", ["NMOS", "PMOS"]),
        ("J", "standard.jft", ["NJF", "PJF"]),
    ];

    public static IEnumerable<string> Lines(NetlistDocument document)
    {
        var imported = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements))
            .Select(e => e.Definition)
            .Where(d => d.ModelText is not null)
            .DistinctBy(d => d.Reference, StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d.Reference, StringComparer.OrdinalIgnoreCase)
            .Select(d => (d.SpicePrefix, Text: d.ModelText!()))
            .ToList();
        var global = Defined(document.RawDirectives);
        global.UnionWith(imported.Where(m => !m.SpicePrefix.Equals("X", StringComparison.OrdinalIgnoreCase)).SelectMany(m => ModelLine().Matches(m.Text)).Select(m => m.Groups[1].Value));
        var parts = document.Elements.Select(e => (Element: e, Models: global))
            .Concat(document.Subcircuits.SelectMany(s =>
            {
                HashSet<string> known = [.. global, .. Defined(s.RawDirectives)];
                known = new(known, StringComparer.OrdinalIgnoreCase);
                return s.Elements.Select(e => (Element: e, Models: known));
            }))
            .ToList();

        // A model that is defined twice is an error, so nothing is loaded for circuits that bring all their models.
        var missing = parts
            .Where(p => p.Element.Definition.ModelParameter is not null)
            .Select(p => (p.Element.Definition.SpicePrefix, Model: FirstWord(p.Element.Definition.ValueOf(p.Element.Definition.ModelParameter!, p.Element.Properties)), p.Models))
            .Where(p => p.Model.Length > 0 && !p.Models.Contains(p.Model))
            .ToList();
        foreach (var (prefix, file, defaults) in Devices)
        {
            var models = missing.Where(m => m.SpicePrefix.Equals(prefix, StringComparison.OrdinalIgnoreCase)).Select(m => m.Model).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in defaults.Where(models.Remove))
            {
                yield return $".model {name} {name}";
            }

            if (models.Count > 0)
            {
                yield return ".lib " + file;
            }
        }

        foreach (var file in parts
            .Select(p => p.Element.Definition.ValueOf(ComponentDefinition.ModelFileParameter, p.Element.Properties)?.Trim('"'))
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase))
        {
            yield return ".lib " + (file!.Contains(' ', StringComparison.Ordinal) ? $"\"{file}\"" : file);
        }

        // An absolute path is always in quotes: it depends on the user's name and can have anything in it.
        foreach (var path in parts.Select(p => p.Element.Definition.ModelPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            yield return $".lib \"{path}\"";
        }

        foreach (var (_, text) in imported)
        {
            yield return text;
        }
    }

    private static HashSet<string> Defined(IEnumerable<RawDirective> directives) =>
        directives.SelectMany(d => ModelLine().Matches(d.Text)).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string FirstWord(string? text) => text?.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    [GeneratedRegex(@"^[ \t]*\.model[ \t]+([^\s(]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ModelLine();
}
