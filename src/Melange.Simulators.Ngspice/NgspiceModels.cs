using Melange.Core.Diagnostics;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// The lines with the models a circuit uses. ngspice comes without a parts library, so a model is one of its defaults
/// (<c>.model NPN NPN</c>), brought along by an imported part, or defined by a directive.
/// </summary>
internal static class NgspiceModels
{
    private static readonly (string Prefix, string[] Names)[] Defaults =
    [
        ("D", ["D"]),
        ("Q", ["NPN", "PNP"]),
        ("M", ["NMOS", "PMOS"]),
        ("J", ["NJF", "PJF"]),
    ];

    public static IEnumerable<string> Lines(NetlistDocument document)
    {
        var missing = ModelReferences.Missing(document).ToList();
        return Defaults
            .SelectMany(d => d.Names.Where(n => missing.Any(m => IsDefault(m) && Is(m, d.Prefix) && m.Model.Equals(n, StringComparison.OrdinalIgnoreCase))))
            .Select(n => $".model {n} {n}")
            .Concat(ModelReferences.Imported(document));
    }

    public static IEnumerable<Diagnostic> Validate(NetlistDocument document)
    {
        // A file can have the model; ngspice reports it when it has not.
        var hasFiles = document.RawDirectives.Concat(document.Subcircuits.SelectMany(s => s.RawDirectives))
            .SelectMany(d => d.Text.ReplaceLineEndings("\n").Split('\n'))
            .Any(l => l.Trim().Split([' ', '\t'], 2)[0].ToLowerInvariant() is ".lib" or ".inc" or ".include");
        foreach (var reference in ModelReferences.Missing(document).Where(m => !hasFiles && !IsDefault(m)))
        {
            yield return Diagnostic.Error(NgspiceCodes.MissingModel,
                $"{reference.Element.Designator} uses the model {reference.Model}, which the project does not have. ngspice has no parts library of its own: add the model with a .model or .include directive, or import it.")
                .For(reference.Element.Origin.Object);
        }

        foreach (var element in document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)))
        {
            if (element.Definition.ModelText is { } model && NgspiceSafety.Problem(model()) is { } problem)
            {
                yield return Diagnostic.Error(NgspiceCodes.RunsCommands, $"The model of {element.Designator} {problem}. Melange does not run it.").For(element.Origin.Object);
            }
        }
    }

    private static bool IsDefault(ModelReference reference) =>
        Defaults.Any(d => Is(reference, d.Prefix) && d.Names.Contains(reference.Model, StringComparer.OrdinalIgnoreCase));

    private static bool Is(ModelReference reference, string prefix) =>
        reference.Element.Definition.SpicePrefix.Equals(prefix, StringComparison.OrdinalIgnoreCase);
}
