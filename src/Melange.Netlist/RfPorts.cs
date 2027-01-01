using System.Globalization;
using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library.Basic;
using Melange.Schematic;

namespace Melange.Netlist;

/// <summary>The RF ports of a circuit, between which S-parameters are measured, and what is wrong with them.</summary>
public static class RfPorts
{
    public const string MissingCode = "rf-port.missing";
    public const string NumberCode = "rf-port.number";
    public const string ImpedanceCode = "rf-port.impedance";
    public const string PlaceCode = "rf-port.place";
    public const string NoiseCode = "rf-port.noise";

    public const string NumberParameter = "number";
    public const string ImpedanceParameter = "z0";

    public static bool IsPort(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Definition.Reference.Equals(BasicLibrary.RfPort.Reference, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A port's impedance in SPICE notation, or null when it has none.</summary>
    public static string? ImpedanceOf(NetlistElement element) =>
        IsPort(element) && element.Definition.ValueOf(ImpedanceParameter, element.Properties) is { } value ? element.Definition.SpiceText(ImpedanceParameter, value) : null;

    /// <summary>
    /// The names of the results of S-parameters, the likeliest first: <c>S11</c>, <c>S21</c>, and for the noise figure <c>NF</c>,
    /// <c>NFmin</c> and <c>Rn</c>; then the admittances and impedances.
    /// </summary>
    public static IReadOnlyList<string> ResultNames(int ports, bool noise)
    {
        var numbers = Enumerable.Range(1, ports).ToList();
        IEnumerable<string> Of(char kind) => numbers.SelectMany(from => numbers.Select(to => string.Create(CultureInfo.InvariantCulture, $"{kind}{to}{(to > 9 || from > 9 ? "_" : "")}{from}")));
        return [.. Of('S'), .. noise ? ["NF", "NFmin", "Rn"] : Array.Empty<string>(), .. Of('Y'), .. Of('Z')];
    }

    /// <summary>What keeps S-parameters from being measured: no ports, and those with a repeated or missing number, without an impedance or inside a block.</summary>
    public static IEnumerable<Diagnostic> Problems(NetlistDocument document, SParameters analysis)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(analysis);
        foreach (var inside in document.Subcircuits.SelectMany(s => s.Elements).Where(IsPort))
        {
            yield return Diagnostic.Error(PlaceCode, $"{inside.Designator} is inside a block. S-parameters need the RF ports on the main sheet.").For(inside.Origin.Object);
        }

        var ports = document.Elements.Where(IsPort).ToList();
        if (ports.Count == 0)
        {
            yield return Diagnostic.Error(MissingCode, "S-parameters need at least one RF port. Place the RF port part where the circuit is driven and where it is loaded.");
            yield break;
        }

        if (analysis.Noise && ports.Count != 2)
        {
            yield return Diagnostic.Error(NoiseCode, $"The noise figure needs exactly two RF ports; this circuit has {ports.Count}. Add or remove a port, or turn the noise figure off in the profile.");
        }

        var numbers = ports.ToDictionary(p => p, NumberOf);
        foreach (var port in ports)
        {
            if (Value(port, ImpedanceParameter) is not > 0)
            {
                yield return Diagnostic.Error(ImpedanceCode, $"{port.Designator} needs an impedance that is a number above 0, such as 50.").For(port.Origin.Object);
            }

            if (numbers[port] is not { } number)
            {
                yield return Diagnostic.Error(NumberCode, $"{port.Designator} needs a port number: 1, 2, and so on.").For(port.Origin.Object);
            }
            else if (ports.Find(p => p != port && numbers[p] == number) is { } other)
            {
                yield return Diagnostic.Error(NumberCode, $"{port.Designator} and {other.Designator} are both port {number}. Give each port a number of its own.").For(port.Origin.Object);
            }
            else if (number > 1 && !numbers.ContainsValue(number - 1))
            {
                yield return Diagnostic.Error(NumberCode, $"{port.Designator} is port {number}, but there is no port {number - 1}. Number the ports from 1 without gaps.").For(port.Origin.Object);
            }
        }
    }

    /// <summary>The values a new part starts with: for a port, the first number that no other has.</summary>
    public static PropertyBag ValuesOfNew(ComponentRef part, IEnumerable<ComponentInstance> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (!part.ToString().Equals(BasicLibrary.RfPort.Reference, StringComparison.OrdinalIgnoreCase))
        {
            return PropertyBag.Empty;
        }

        var used = parts.Where(p => p.Definition.Equals(part)).Select(p => p.Properties.GetValueOrDefault(NumberParameter)?.Trim()).ToHashSet();
        return PropertyBag.Create([(NumberParameter, Enumerable.Range(1, used.Count + 1).Select(n => n.ToString(CultureInfo.InvariantCulture)).First(n => !used.Contains(n)))]);
    }

    private static int? NumberOf(NetlistElement port) => Value(port, NumberParameter) is { } number and >= 1 and <= 1000 && number == Math.Floor(number) ? (int)number : null;

    private static double? Value(NetlistElement port, string parameter) =>
        port.Definition.ValueOf(parameter, port.Properties) is { } text && EngineeringNotation.TryParse(text, out var value, out _) && !value.IsExpression && double.IsFinite(value.Number) ? value.Number : null;
}
