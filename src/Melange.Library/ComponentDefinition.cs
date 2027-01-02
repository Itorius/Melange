using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library.CodeBlocks;
using Melange.Library.VerilogA;

namespace Melange.Library;

public enum ComponentKind
{
    /// <summary>A circuit element that becomes one netlist line.</summary>
    Element,

    /// <summary>A ground symbol: its pin is SPICE node 0 and it adds no netlist line.</summary>
    Ground,

    /// <summary>A jumper: its two pins are one net, called what it is called at the second pin, and it adds no netlist line.</summary>
    Jumper,
}

/// <summary>
/// How a component becomes a netlist line: its SPICE prefix, pins in SPICE node order,
/// parameters, and a template, optionally overridden per simulator dialect
/// (docs/architecture/03-schematic-model.md, "Components and the library"). Definitions are
/// identified by <see cref="Reference"/>; they do not compare by value.
/// </summary>
public sealed partial class ComponentDefinition
{
    public const string NamePlaceholder = "name";
    public const string NodesPlaceholder = "nodes";

    /// <summary>
    /// <c>{pin_S}</c> is the node of pin S, for parts that name a node twice (a MOSFET whose body is its source).
    /// </summary>
    public const string PinPlaceholderPrefix = "pin_";

    /// <summary><c>{node_2}</c> is the node of the second pin, for parts whose nodes are not simply their pins in order.</summary>
    public const string NodePlaceholderPrefix = "node_";

    /// <summary>The parameter with the file that defines the part's model or subcircuit; the netlist loads it.</summary>
    public const string ModelFileParameter = "modelfile";

    /// <summary>The property with which one part has another SPICE prefix than its definition, see <see cref="WithPrefix"/>.</summary>
    public const string PrefixProperty = "prefix";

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
    /// <remarks>Dialect ids ignore case, so two entries that differ only in case are an error.</remarks>
    public ImmutableDictionary<string, SpiceTemplate> DialectTemplates
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableDictionary.CreateBuilder<string, SpiceTemplate>(StringComparer.OrdinalIgnoreCase);
            foreach (var (dialect, template) in value)
            {
                ArgumentNullException.ThrowIfNull(template);
                if (!builder.TryAdd(dialect, CheckTemplate(template)))
                {
                    throw new ArgumentException($"{Reference} has two templates for dialect '{dialect}'.", nameof(value));
                }
            }

            field = builder.ToImmutable();
        }
    } = ImmutableDictionary<string, SpiceTemplate>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    public string Description { get; init; } = "";

    /// <summary>The library category to list it in; null for the one its SPICE prefix belongs to.</summary>
    public string? Category { get; init; }

    /// <summary>The parameter that names the part's <c>.model</c>; null for parts without one.</summary>
    public string? ModelParameter { get; init; }

    /// <summary>
    /// Gives the <c>.subckt</c> or <c>.model</c> that the part's line refers to, for parts that bring their own: the netlist has
    /// it once, however many parts use it. Null for parts whose model is elsewhere.
    /// </summary>
    public Func<string>? ModelText { get; init; }

    /// <summary>
    /// The full path of a file that has to be loaded whole for the part's line, because only the simulator can read it (an
    /// encrypted model). Null for other parts.
    /// </summary>
    public string? ModelPath { get; init; }

    /// <summary>The part's model when it is written in Verilog-A, which has to be built and loaded for a run; null for other parts.</summary>
    public VerilogAModel? VerilogA { get; init; }

    /// <summary>The part's behavior when it is a source file of the project, which has to be built for a run; null for other parts.</summary>
    public CodeBlock? Code { get; init; }

    /// <summary>The node of a pin with nothing on it, for parts that tell unused pins that way; null when it gets a node of its own.</summary>
    public string? UnconnectedNode { get; init; }

    /// <summary>
    /// Makes the definition with another SPICE prefix, for libraries whose parts can say that they are another kind of
    /// element (an LTspice MOSFET symbol with the prefix X is a subcircuit); it gives null for a prefix that cannot be used.
    /// </summary>
    public Func<string, ComponentDefinition?>? WithPrefix { get; init; }

    /// <summary>
    /// Gives the definition for a part whose pins depend on its values, such as the bits of a converter. All of them have the same
    /// reference, parameters and symbol. It gives one also for values that are not valid. Null for other parts.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>, ComponentDefinition>? Variant { get; init; }

    /// <summary>
    /// The definition for a part with these properties: this one, or the one for the part's own prefix or values; null when that prefix cannot be used.
    /// </summary>
    public ComponentDefinition? For(IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        return WithPrefix is not null && properties.TryGetValue(PrefixProperty, out var prefix) && !string.IsNullOrWhiteSpace(prefix)
            ? WithPrefix(prefix.Trim())
            : Variant is not null ? Variant(properties) : this;
    }

    /// <summary>The value of a parameter: the one given, else the default; null when there is none.</summary>
    public string? ValueOf(string parameter, IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        return FindParameter(parameter) is not { } definition ? null
            : properties.TryGetValue(definition.Name, out var given) && !string.IsNullOrWhiteSpace(given) ? given.Trim()
            : definition.Default;
    }

    /// <summary>
    /// A value as <see cref="Render"/> writes it, in SPICE notation (<c>1M</c>, meaning mega, is <c>1meg</c>); the text as it is
    /// when it is not valid or the part has no such parameter.
    /// </summary>
    public string SpiceText(string parameter, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return FindParameter(parameter) is { } definition && TryNormalize(definition, value.Trim(), out var spice, out _) ? spice : value.Trim();
    }

    /// <summary>Which net of a bus a pin is, when every net of that bus is loose, so that one message can speak for them all; null otherwise.</summary>
    /// <param name="pin">The index of the pin.</param>
    /// <param name="isLoose">Whether nothing else is on the net of a pin, by its index.</param>
    public BusBit? LooseBus(int pin, Func<int, bool> isLoose)
    {
        ArgumentNullException.ThrowIfNull(isLoose);
        return Pins[pin].Bus is { } bus && Enumerable.Range(pin - bus.Place, bus.Name.Width).All(isLoose) ? bus : null;
    }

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
    /// falling back to parameter defaults. Numbers are written in SPICE form (<c>1M</c> as typed,
    /// meaning mega, becomes <c>1meg</c>); expressions are passed through. Problems are reported
    /// against <paramref name="instanceId"/>; when there is an error, <see cref="ElementLine.Text"/> is null.
    /// </summary>
    public ElementLine Render(ObjectId instanceId, string designator, IReadOnlyList<string> nodes, IReadOnlyDictionary<string, string> properties, string? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(properties);

        var diagnostics = new DiagnosticCollector();
        if (Kind != ComponentKind.Element)
        {
            return new ElementLine(null, []);
        }

        if (!IsSpiceName(designator))
        {
            diagnostics.Add(Diagnostic.Error(LibraryCodes.InvalidName, $"'{designator}' is not a valid designator: it must not be empty or contain spaces.").For(instanceId));
        }

        if (nodes.Count != Pins.Length)
        {
            diagnostics.Add(Diagnostic.Error(LibraryCodes.PinCount, $"{designator} has {Pins.Length} pins but {nodes.Count} nodes were given.").For(instanceId));
        }

        foreach (var node in nodes.Where(n => !IsSpiceName(n)))
        {
            diagnostics.Add(Diagnostic.Error(LibraryCodes.InvalidName, $"{designator}: '{node}' is not a valid node name.").For(instanceId));
        }

        var template = TemplateFor(dialect);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in Parameters)
        {
            var value = ValueOf(parameter.Name, properties);
            if (value is null)
            {
                if (parameter.Required)
                {
                    diagnostics.Add(Diagnostic.Error(LibraryCodes.MissingParameter, $"{designator} needs a value for '{parameter.NameInText}'.").For(instanceId));
                }

                continue;
            }

            if (!TryNormalize(parameter, value, out var spice, out var problem))
            {
                diagnostics.Add(Diagnostic.Error(LibraryCodes.InvalidParameter, $"{designator}: '{value}' is not a valid {parameter.NameInText}: {problem}").For(instanceId));
                continue;
            }

            if (problem is not null)
            {
                diagnostics.Add(Diagnostic.Warning(LibraryCodes.SuspiciousParameter, $"{designator}: {parameter.NameInText} '{value}': {problem}").For(instanceId));
            }

            if (parameter.IsWritten && !template.Names.Contains(parameter.Name) && properties.ContainsKey(parameter.Name))
            {
                var where = dialect is null ? "the default netlist" : $"{dialect} netlists";
                diagnostics.Add(Diagnostic.Warning(LibraryCodes.UnusedParameter, $"{designator}: {parameter.NameInText} is not supported in {where} and is ignored.").For(instanceId));
            }

            values[parameter.Name] = spice;
        }

        if (diagnostics.HasErrors)
        {
            return new ElementLine(null, diagnostics.ToList());
        }

        var name = ElementName(designator);
        var nodeText = string.Join(' ', nodes);
        var line = template.Render(key =>
            key.Equals(NamePlaceholder, StringComparison.OrdinalIgnoreCase) ? name
            : key.Equals(NodesPlaceholder, StringComparison.OrdinalIgnoreCase) ? nodeText
            : PinIndex(key) is { } pin && pin < nodes.Count ? nodes[pin]
            : values.GetValueOrDefault(key));
        return new ElementLine(line, diagnostics.ToList());
    }

    private static bool IsSpiceName(string? name) =>
        !string.IsNullOrEmpty(name) && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    /// <summary>
    /// Checks a value and converts it to SPICE text. Returns false with an error message, or
    /// true with an optional warning in <paramref name="problem"/>.
    /// </summary>
    private static bool TryNormalize(ParameterDefinition parameter, string value, out string spice, out string? problem)
    {
        spice = value;
        problem = null;
        if (value.Any(char.IsControl))
        {
            problem = "it must be on one line.";
            return false;
        }

        switch (parameter.Kind)
        {
            case ParameterKind.Number when parameter.IsEquation(value):
                return true;
            case ParameterKind.Number:
                return TryNumber(value, out spice, out problem);
            case ParameterKind.NumberList:
                return TryNumberList(value, out spice, out problem);
            case ParameterKind.SourceValue:
                if (EngineeringNotation.TryParse(value, out _, out _))
                {
                    return TryNumber(value, out spice, out problem);
                }

                if (TrySourceFunction(value, out spice, out problem))
                {
                    return true;
                }

                problem ??= "expected a number, an {expression} or a waveform such as PULSE(...).";
                return false;
            default:
                return true;
        }
    }

    private static bool TryNumber(string value, out string spice, out string? problem)
    {
        spice = value;
        if (!EngineeringNotation.TryParse(value, out var parsed, out var diagnostic))
        {
            problem = diagnostic!.Message;
            return false;
        }

        problem = diagnostic?.Message;
        spice = parsed.ToSpiceString();
        return true;
    }

    private static bool TryNumberList(string value, out string spice, out string? problem)
    {
        spice = value;
        problem = null;
        var parts = new List<string>();
        foreach (var token in NumberLists.Split(value))
        {
            if (!TryNumber(token, out var part, out var tokenProblem))
            {
                problem = tokenProblem;
                return false;
            }

            problem ??= tokenProblem;
            parts.Add(part);
        }

        if (parts.Count == 0)
        {
            problem = "expected at least one number.";
            return false;
        }

        spice = string.Join(' ', parts);
        return true;
    }

    /// <summary>A waveform such as <c>PULSE(0 1 0 1n 1n 5u 10u)</c>; its numeric arguments are converted to SPICE form.</summary>
    private static bool TrySourceFunction(string value, out string spice, out string? problem)
    {
        spice = value;
        problem = null;

        // LTspice's PWL from a file or with repeats, and .wav input: its own syntax, kept as written.
        if (SourceWaveform.IsLTspiceForm(value))
        {
            return true;
        }

        if (!SourceWaveform.TrySplit(value, out var function, out var inner))
        {
            return false;
        }

        // Arguments are separated by spaces or commas; brace expressions and anything nested stay as written.
        var arguments = new List<string>();
        var isPwl = function == "PWL";
        foreach (var token in SourceWaveform.ArgumentsOf(inner))
        {
            if (token.Contains('{', StringComparison.Ordinal) || token.Contains('(', StringComparison.Ordinal))
            {
                arguments.Add(token);
                continue;
            }

            if (!TryNumber(token, out var argument, out var argumentProblem))
            {
                problem = $"'{token}' in {function}(...) is not a number: {argumentProblem}";
                return false;
            }

            problem ??= argumentProblem;

            // In a PWL list, +1n is a time after the point before it.
            arguments.Add(isPwl && token[0] == '+' ? "+" + argument : argument);
        }

        spice = $"{function}({string.Join(' ', arguments)})";
        return true;
    }

    /// <summary>The index of the pin a <c>{pin_X}</c> or <c>{node_2}</c> placeholder names, or null.</summary>
    private int? PinIndex(string key)
    {
        if (key.StartsWith(NodePlaceholderPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(key.AsSpan(NodePlaceholderPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
            number >= 1 && number <= Pins.Length)
        {
            return number - 1;
        }

        if (!key.StartsWith(PinPlaceholderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var pin = key[PinPlaceholderPrefix.Length..];
        for (var i = 0; i < Pins.Length; i++)
        {
            if (string.Equals(Pins[i].Name, pin, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return null;
    }

    private SpiceTemplate CheckTemplate(SpiceTemplate template)
    {
        foreach (var name in template.Names)
        {
            if (!name.Equals(NamePlaceholder, StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(NodesPlaceholder, StringComparison.OrdinalIgnoreCase) &&
                PinIndex(name) is null &&
                FindParameter(name) is null)
            {
                throw new ArgumentException($"Template '{template}' of {Reference} refers to unknown parameter '{name}'.");
            }
        }

        return template;
    }
}

/// <summary>A rendered netlist line (null when there were errors, or for a ground or jumper) and the problems found.</summary>
public sealed record ElementLine(string? Text, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>Diagnostic codes reported by component definitions.</summary>
public static class LibraryCodes
{
    public const string MissingParameter = "component.missing-parameter";
    public const string InvalidParameter = "component.invalid-parameter";
    public const string PinCount = "component.pin-count";
    public const string InvalidName = "component.invalid-name";
    public const string SuspiciousParameter = "component.suspicious-parameter";
    public const string UnusedParameter = "component.unused-parameter";
}
