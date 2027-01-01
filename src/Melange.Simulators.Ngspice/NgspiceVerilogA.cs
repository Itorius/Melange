using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Library.VerilogA;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// The lines of a part with a Verilog-A model, which ngspice loads as a device with the letter N. Most parameters belong to a <c>.model</c> there, so
/// every part gets one of its own, unless it names one of the project's.
/// </summary>
internal static partial class NgspiceVerilogA
{
    /// <summary>The problems of a circuit's Verilog-A parts.</summary>
    public static IEnumerable<Diagnostic> Problems(NetlistDocument document)
    {
        var elements = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).Where(e => e.Definition.VerilogA is not null).ToList();
        if (elements.Count == 0)
        {
            yield break;
        }

        var types = document.RawDirectives.Concat(document.Subcircuits.SelectMany(s => s.RawDirectives))
            .SelectMany(d => ModelLine().Matches(d.Text)).ToLookup(m => m.Groups["name"].Value, m => m.Groups["type"].Value, StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, (string Hash, string Designator)>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in elements)
        {
            var model = element.Definition.VerilogA!;
            if (!byName.TryAdd(model.Module, (model.Hash, element.Designator)) && byName[model.Module] is var other && other.Hash != model.Hash)
            {
                yield return Diagnostic.Error(NgspiceCodes.UnsupportedPart, $"{element.Designator} and {other.Designator} both have a Verilog-A module {model.Module}, but not the same one. ngspice cannot have both in one circuit.").For(element.Origin.Object);
            }

            if (model.CompiledPath is not null && model.NetlistName != model.Module)
            {
                yield return Diagnostic.Error(NgspiceCodes.UnsupportedPart, $"The module of {element.Designator} is called {model.Module}, like something of ngspice's own, so ngspice would not find it. Import its source instead: Melange can give it another name.").For(element.Origin.Object);
            }

            if (ModelOf(element) is { } used && types[used].ToList() is { Count: > 0 } found && !found.Contains(model.NetlistName, StringComparer.OrdinalIgnoreCase))
            {
                yield return Diagnostic.Error(NgspiceCodes.MissingModel, $"{element.Designator} uses the model {used}, which is for {found[0]}. A model for this part is: .model {used} {model.NetlistName} <parameter>=<value>").For(element.Origin.Object);
            }

            if (ModelOf(element) is { } name && Given(element).Where(p => !model.InstanceParameters.Contains(p.Name)).Select(p => p.Name).ToList() is { Count: > 0 } ignored)
            {
                yield return Diagnostic.Warning(NgspiceCodes.ModelDiffers, $"{element.Designator} uses the model {name}, which has its own values: {string.Join(", ", ignored.Take(5))}{(ignored.Count > 5 ? " and others" : "")} of the part {(ignored.Count == 1 ? "is" : "are")} ignored.").For(element.Origin.Object);
            }
        }
    }

    /// <summary>What follows the nodes on the part's line, and its <c>.model</c> line; null for the latter when the project has it.</summary>
    public static (string Line, string? ModelLine) Lines(NetlistElement element, VerilogAModel model)
    {
        var given = Given(element).ToList();
        var own = ModelOf(element);
        var name = own ?? $"{Parasitics.Added}{element.Name}";
        return (
            string.Join(' ', [name, .. given.Where(p => model.InstanceParameters.Contains(p.Name)).Select(Written)]),
            own is null ? string.Join(' ', [".model", name, model.NetlistName, .. given.Where(p => !model.InstanceParameters.Contains(p.Name)).Select(Written)]) : null);

        static string Written((string Name, string Value) parameter) => $"{parameter.Name}={parameter.Value}";
    }

    private static string? ModelOf(NetlistElement element) =>
        element.Definition.ModelParameter is { } parameter && element.Definition.ValueOf(parameter, element.Properties) is { Length: > 0 } name ? name.Split(' ')[0] : null;

    private static IEnumerable<(string Name, string Value)> Given(NetlistElement element)
    {
        foreach (var parameter in element.Definition.Parameters.Where(p => p.Name != element.Definition.ModelParameter && VerilogAModel.IsName(p.Name)))
        {
            if (element.Definition.ValueOf(parameter.Name, element.Properties) is { Length: > 0 } value)
            {
                yield return (parameter.Name, parameter.Kind == ParameterKind.Text ? $"\"{value.Trim('"').Replace("\"", "", StringComparison.Ordinal)}\"" : element.Definition.SpiceText(parameter.Name, value));
            }
        }
    }

    [GeneratedRegex(@"^[ \t]*\.model[ \t]+(?<name>[^\s(]+)[ \t]+(?<type>[^\s(]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ModelLine();
}
