using System.Collections.Immutable;

namespace Melange.Library.VerilogA;

public enum VerilogAType
{
    Real,
    Integer,
    Text,
}

/// <summary>A parameter of a module.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">What values it takes.</param>
/// <param name="Default">The value it has when none is given, as a number in Melange's notation or as written; null when that is not known.</param>
/// <param name="Description">What the source says it is.</param>
/// <param name="Unit">Its unit, as the source writes it; empty for none.</param>
/// <param name="IsInstance">Whether each part has its own value, and not the model.</param>
public sealed record VerilogAParameter(string Name, VerilogAType Type, string? Default, string Description, string Unit, bool IsInstance);

/// <summary>A module, which is one part.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Ports">Its pins, in order.</param>
/// <param name="Parameters">Its parameters, in order, without those Melange cannot set.</param>
/// <param name="Description">What the source says it is; empty when it does not.</param>
public sealed record VerilogAModule(string Name, ImmutableArray<string> Ports, ImmutableArray<VerilogAParameter> Parameters, string Description)
{
    /// <summary>The parameters that are lists of numbers, which a part cannot set.</summary>
    public ImmutableArray<string> Lists { get; init; } = [];

    /// <summary>Why it cannot be a part, in words that end a sentence; null when it can.</summary>
    public string? Problem { get; init; }
}
