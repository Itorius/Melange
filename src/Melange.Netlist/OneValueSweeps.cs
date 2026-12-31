using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Units;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>
/// Replaces the sweeps of a document that have one value by that value, for LTspice, which refuses such a <c>.step</c> ("This
/// results in only one step") even next to other sweeps. It also refuses a second definition of a parameter or of the
/// temperature, so an existing one is changed where it is. Confirmed with LTspice 26.2.1.
/// </summary>
public sealed partial class OneValueSweeps
{
    private const string TemperatureOption = "temp";

    private readonly Dictionary<ObjectId, string> _sources = [];
    private readonly List<string> _lines = [];
    private readonly List<(string Target, string Value)> _values = [];

    private OneValueSweeps(NetlistDocument document) => Document = document;

    /// <summary>The document without these sweeps, and with their values in its directives and options.</summary>
    public NetlistDocument Document { get; private set; }

    /// <summary>Statements to add, for what the document did not define.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>What was swept, and its value.</summary>
    public IReadOnlyList<(string Target, string Value)> Values => _values;

    public static OneValueSweeps Of(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var result = new OneValueSweeps(document);
        foreach (var sweep in document.Profile.Sweeps)
        {
            if (sweep.OnlyValue is { } value && result.Set(sweep, EngineeringNotation.FormatSpice(value)))
            {
                result._values.Add((sweep.Target, EngineeringNotation.FormatSpice(value)));
                result.Document = result.Document with { Profile = result.Document.Profile with { Sweeps = result.Document.Profile.Sweeps.Remove(sweep) } };
            }
        }

        return result;
    }

    /// <summary>The netlist line of a part, with the value of its sweep if it is a source that has one.</summary>
    public string Apply(ObjectId component, string line) =>
        _sources.TryGetValue(component, out var value)
            ? PlainSource().Replace(SourceLine.WithDcValue(line, value), "${start} ${rest}")
            : line;

    /// <summary>Sets what is swept; false when there is no such source, which the dialect reports.</summary>
    private bool Set(ParameterSweep sweep, string value)
    {
        if (sweep.Kind == SweepTargetKind.Parameter)
        {
            if (!Change(text => BlockParameters.WithValue(text, sweep.Target, value)))
            {
                _lines.Add($".param {sweep.Target}={value}");
            }

            return true;
        }

        if (NetlistNames.FindElement(Document, sweep.Target) is { } source)
        {
            if (source.Definition.SpicePrefix is not ("V" or "I"))
            {
                return false;
            }

            _sources[source.Origin.Object] = value;
            return true;
        }

        if (!sweep.IsTemperature)
        {
            return false;
        }

        var isSet = Change(text => TemperatureCard().IsMatch(text) || TemperatureInOptions().IsMatch(text)
            ? TemperatureInOptions().Replace(TemperatureCard().Replace(text, m => $"{m.Groups["card"].Value} {value}"), m => m.Groups["start"].Value + value)
            : null);
        if (Document.Profile.Options.Keys.FirstOrDefault(k => k.Equals(TemperatureOption, StringComparison.OrdinalIgnoreCase)) is { } option)
        {
            Document = Document with { Profile = Document.Profile.WithOption(option, value) };
            isSet = true;
        }

        if (!isSet)
        {
            _lines.Add($".temp {value}");
        }

        return true;
    }

    /// <summary>Changes the directives that define something, for which <paramref name="change"/> has a text; false when none does.</summary>
    private bool Change(Func<string, string?> change)
    {
        var changed = Document.RawDirectives.Select(d => change(d.Text) is { } text ? d with { Text = text } : null).ToList();
        Document = Document with { RawDirectives = [.. Document.RawDirectives.Select((d, i) => changed[i] ?? d)] };
        return changed.Exists(d => d is not null);
    }

    /// <summary>What <see cref="SourceLine"/> writes for a source without a waveform, where the word DC is not needed.</summary>
    [GeneratedRegex(@"^(?<start>\S+ \S+ \S+) DC (?<rest>\S+( AC .*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainSource();

    [GeneratedRegex(@"^(?<card>[ \t]*\.temp)[ \t]+[^;\r\n]*[^;\s]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex TemperatureCard();

    [GeneratedRegex(@"^(?<start>[ \t]*\.opt\w*[ \t][^;\r\n]*?\btemp[ \t]*=[ \t]*)[^\s;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex TemperatureInOptions();
}
