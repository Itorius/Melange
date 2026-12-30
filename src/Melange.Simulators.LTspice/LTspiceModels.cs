using Melange.Netlist;

namespace Melange.Simulators.LTspice;

/// <summary>
/// The lines that load the models a circuit uses, which LTspice's own netlister adds too: the default models
/// (<c>.model D D</c>), the standard component databases (<c>.lib standard.dio</c>), and the files the symbols name
/// (<c>.lib LTC.lib</c>). LTspice finds them in its own library by name. Imported parts bring the text of their models.
/// </summary>
internal static class LTspiceModels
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
        var missing = ModelReferences.Missing(document).ToList();
        foreach (var (prefix, file, defaults) in Devices)
        {
            var models = missing.Where(m => m.Element.Definition.SpicePrefix.Equals(prefix, StringComparison.OrdinalIgnoreCase)).Select(m => m.Model).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in defaults.Where(models.Remove))
            {
                yield return $".model {name} {name}";
            }

            if (models.Count > 0)
            {
                yield return ".lib " + file;
            }
        }

        var parts = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).ToList();
        foreach (var file in parts
            .Select(ModelReferences.FileOf)
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase))
        {
            yield return ".lib " + (file!.Contains(' ', StringComparison.Ordinal) ? $"\"{file}\"" : file);
        }

        // An absolute path is always in quotes: it depends on the user's name and can have anything in it.
        foreach (var path in parts.Select(p => p.Definition.ModelPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            yield return $".lib \"{path}\"";
        }

        foreach (var text in ModelReferences.Imported(document))
        {
            yield return text;
        }
    }
}
