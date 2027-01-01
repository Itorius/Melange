using System.Text.RegularExpressions;
using Melange.Core.Units;

namespace Melange.Library;

/// <summary>What a parameter value may look like.</summary>
public enum ParameterKind
{
    /// <summary>A number in engineering notation (<c>4k7</c>) or a brace expression (<c>{R*2}</c>).</summary>
    Number,

    /// <summary>A number or expression, or a source waveform such as <c>PULSE(0 1 0 1n 1n 5u 10u)</c>.</summary>
    SourceValue,

    /// <summary>One or more numbers separated by spaces, such as an AC magnitude and phase (<c>1 90</c>).</summary>
    NumberList,

    /// <summary>Free text on one line, such as a model name.</summary>
    Text,
}

/// <summary>One parameter of a component: its name, kind, unit and whether it must be given.</summary>
/// <param name="Name">The name used in templates and stored in the instance's properties.</param>
/// <param name="Kind">What values are valid.</param>
/// <param name="Unit">The unit for display, or null.</param>
/// <param name="Required">Whether a value must be present (the default counts).</param>
/// <param name="Default">The value used when the instance has none, or null.</param>
/// <param name="Description">A short help text.</param>
public sealed partial record ParameterDefinition(
    string Name,
    ParameterKind Kind = ParameterKind.Number,
    Unit? Unit = null,
    bool Required = false,
    string? Default = null,
    string Description = "")
{
    /// <summary>For display: the value that applies when none is given, if that is decided elsewhere (by a block's sheet).</summary>
    public string? Inherited { get; init; }

    /// <summary>False for a parameter that Melange itself uses, so that a dialect may leave it off the part's line (its tolerance, the file with its model, or the number of an RF port).</summary>
    public bool IsWritten { get; init; } = true;

    /// <summary>For display: a name in words, such as <c>Series resistance</c> for <c>rser</c>; null when <see cref="Name"/> is shown.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The name to show inside a sentence: <c>series resistance</c>, but <c>AC magnitude</c>.</summary>
    public string NameInText => DisplayName is not { Length: > 1 } name ? Name : char.IsUpper(name[1]) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>For display: the heading that this parameter and the ones after it with the same go under; null for none.</summary>
    public string? Group { get; init; }

    /// <summary>
    /// Whether a number may also be an equation or a set of settings, as LTspice has for resistors, capacitors and
    /// inductors: <c>R=V(a)*2</c>, <c>Q=1n*x</c>, <c>Hc=16 Bs=.44 Br=.10</c>. Those are written as typed.
    /// </summary>
    public bool AllowsEquation { get; init; }

    /// <summary>Whether the value is an equation, for a parameter that allows them.</summary>
    public bool IsEquation(string? value) => AllowsEquation && value is not null && Equation().IsMatch(value);

    [GeneratedRegex(@"^\s*[A-Za-z]\w*\s*=\s*\S", RegexOptions.CultureInvariant)]
    private static partial Regex Equation();
}
