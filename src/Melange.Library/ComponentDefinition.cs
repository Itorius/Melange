using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Library;

public enum ComponentKind
{
    /// <summary>A circuit element that becomes one netlist line.</summary>
    Element,

    /// <summary>A ground symbol: its pin is SPICE node 0 and it adds no netlist line.</summary>
    Ground,
}

/// <summary>
/// How a component becomes a netlist line: its SPICE prefix, pins in SPICE node order,
/// parameters, and a template, optionally overridden per simulator dialect
/// (docs/architecture/03-schematic-model.md, "Components and the library").
/// </summary>
public sealed record ComponentDefinition
{
    public const string NamePlaceholder = "name";
    public const string NodesPlaceholder = "nodes";

    public ComponentDefinition(
        string source,
        string name,
        string spicePrefix,
        ImmutableArray<PinDefinition> pins,
        ImmutableArray<ParameterDefinition> parameters,
        string template,
        ComponentKind kind = ComponentKind.Element)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(spicePrefix);
        if (kind == ComponentKind.Element && (spicePrefix.Length != 1 || !char.IsAsciiLetter(spicePrefix[0])))
        {
            throw new ArgumentException($"'{spicePrefix}' is not a SPICE prefix; expected one letter.", nameof(spicePrefix));
        }

        Source = source;
        Name = name;
        SpicePrefix = spicePrefix;
        Pins = pins.IsDefault ? [] : pins;
        Parameters = parameters.IsDefault ? [] : parameters;
        Kind = kind;
        Template = CheckTemplate(SpiceTemplate.Parse(template));
    }

    public string Source { get; }

    public string Name { get; }

    /// <summary><c>source:name</c>, the form a schematic stores.</summary>
    public string Reference => $"{Source}:{Name}";

    public string SpicePrefix { get; }

    /// <summary>Pins in SPICE node order.</summary>
    public ImmutableArray<PinDefinition> Pins { get; }

    public ImmutableArray<ParameterDefinition> Parameters { get; }

    public ComponentKind Kind { get; }

    public SpiceTemplate Template { get; }

    /// <summary>Templates for dialects whose syntax differs, by dialect id (<c>ltspice</c>, <c>ngspice</c>).</summary>
    public ImmutableDictionary<string, SpiceTemplate> DialectTemplates
    {
        get;
        init => field = value.ToImmutableDictionary(t => t.Key, t => CheckTemplate(t.Value), StringComparer.OrdinalIgnoreCase);
    } = ImmutableDictionary<string, SpiceTemplate>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    public string Description { get; init; } = "";

    public ParameterDefinition? FindParameter(string name) =>
        Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public SpiceTemplate TemplateFor(string? dialect) =>
        dialect is not null && DialectTemplates.TryGetValue(dialect, out var template) ? template : Template;

    /// <summary>
    /// The SPICE element name for a designator: the designator itself when it starts with the
    /// prefix (<c>R1</c>, <c>Rload</c>), otherwise prefixed (<c>1</c> becomes <c>R1</c>).
    /// </summary>
    public string ElementName(string designator)
    {
        ArgumentNullException.ThrowIfNull(designator);
        return designator.StartsWith(SpicePrefix, StringComparison.OrdinalIgnoreCase) ? designator : SpicePrefix + designator;
    }

    /// <summary>
    /// Renders the netlist line of one instance. Values come from <paramref name="properties"/>,
    /// falling back to parameter defaults. Problems are reported against <paramref name="instanceId"/>;
    /// when there is an error, <see cref="ElementLine.Text"/> is null.
    /// </summary>
    public ElementLine Render(ObjectId instanceId, string designator, IReadOnlyList<string> nodes, IReadOnlyDictionary<string, string> properties, string? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(properties);

        var diagnostics = new DiagnosticCollector();
        if (Kind == ComponentKind.Ground)
        {
            return new ElementLine(null, []);
        }

        if (nodes.Count != Pins.Length)
        {
            diagnostics.Add(Diagnostic.Error(LibraryCodes.PinCount, $"{designator} has {Pins.Length} pins but {nodes.Count} nodes were given.").For(instanceId));
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in Parameters)
        {
            var value = properties.TryGetValue(parameter.Name, out var given) && !string.IsNullOrWhiteSpace(given) ? given.Trim() : parameter.Default;
            if (value is null)
            {
                if (parameter.Required)
                {
                    diagnostics.Add(Diagnostic.Error(LibraryCodes.MissingParameter, $"{designator} needs a value for '{parameter.Name}'.").For(instanceId));
                }

                continue;
            }

            if (Validate(parameter, value) is { } problem)
            {
                diagnostics.Add(Diagnostic.Error(LibraryCodes.InvalidParameter, $"{designator}: '{value}' is not a valid {parameter.Name}: {problem}").For(instanceId));
                continue;
            }

            values[parameter.Name] = value;
        }

        if (diagnostics.HasErrors)
        {
            return new ElementLine(null, diagnostics.ToList());
        }

        var name = ElementName(designator);
        var nodeText = string.Join(' ', nodes);
        var line = TemplateFor(dialect).Render(key =>
            key.Equals(NamePlaceholder, StringComparison.OrdinalIgnoreCase) ? name
            : key.Equals(NodesPlaceholder, StringComparison.OrdinalIgnoreCase) ? nodeText
            : values.GetValueOrDefault(key));
        return new ElementLine(line, diagnostics.ToList());
    }

    private static string? Validate(ParameterDefinition parameter, string value)
    {
        if (value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal))
        {
            return "it must be on one line.";
        }

        switch (parameter.Kind)
        {
            case ParameterKind.Number:
                return EngineeringNotation.TryParse(value, out _, out var diagnostic) ? null : diagnostic!.Message;
            case ParameterKind.SourceValue:
                if (EngineeringNotation.TryParse(value, out _, out _))
                {
                    return null;
                }

                return IsSourceFunction(value) ? null : "expected a number, an {expression} or a waveform such as PULSE(...).";
            default:
                return null;
        }
    }

    private static readonly string[] SourceFunctions = ["PULSE", "SINE", "SIN", "EXP", "SFFM", "PWL"];

    private static bool IsSourceFunction(string value)
    {
        var open = value.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !value.EndsWith(')') || !SourceFunctions.Contains(value[..open].Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var depth = 0;
        foreach (var c in value[open..])
        {
            depth += c switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    private SpiceTemplate CheckTemplate(SpiceTemplate template)
    {
        foreach (var name in template.Names)
        {
            if (!name.Equals(NamePlaceholder, StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(NodesPlaceholder, StringComparison.OrdinalIgnoreCase) &&
                FindParameter(name) is null)
            {
                throw new ArgumentException($"Template '{template}' of {Reference} refers to unknown parameter '{name}'.");
            }
        }

        return template;
    }
}

/// <summary>A rendered netlist line (null when there were errors, or for a ground) and the problems found.</summary>
public sealed record ElementLine(string? Text, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>Diagnostic codes reported by component definitions.</summary>
public static class LibraryCodes
{
    public const string MissingParameter = "component.missing-parameter";
    public const string InvalidParameter = "component.invalid-parameter";
    public const string PinCount = "component.pin-count";
}
