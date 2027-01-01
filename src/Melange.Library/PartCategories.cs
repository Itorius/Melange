namespace Melange.Library;

/// <summary>
/// The categories of basic parts, shared by every library source so that Melange's and a simulator's parts of
/// one kind are listed together. A source may use other categories too, such as LTspice's symbol folders.
/// </summary>
public static class PartCategories
{
    public const string Passives = "Passives";
    public const string Sources = "Sources";
    public const string Ground = "Ground";
    public const string Semiconductors = "Semiconductors";
    public const string DependentSources = "Dependent sources";
    public const string ControlledSwitches = "Controlled switches";
    public const string TransmissionLines = "Transmission lines";
    public const string FunctionBlocks = "Function blocks";

    public const string Logic = "Logic";

    /// <summary>Parts from model files that the user imported.</summary>
    public const string Imported = "Imported models";

    /// <summary>Parts that fit no category.</summary>
    public const string Other = "Other";

    /// <summary>The categories of basic parts in the order to list them; <see cref="Other"/> is not one of them.</summary>
    public static IReadOnlyList<string> Basic { get; } = [Passives, Sources, Ground, Semiconductors, DependentSources, ControlledSwitches, TransmissionLines, FunctionBlocks, Logic];

    /// <summary>The category of a SPICE element, by the first letter of its prefix (<c>R</c>, <c>QN</c>).</summary>
    public static string OfPrefix(string spicePrefix)
    {
        ArgumentNullException.ThrowIfNull(spicePrefix);
        return spicePrefix.Length == 0 ? Other : char.ToUpperInvariant(spicePrefix[0]) switch
        {
            'R' or 'C' or 'L' or 'K' => Passives,
            'V' or 'I' => Sources,
            'D' or 'Q' or 'M' or 'J' or 'Z' => Semiconductors,
            'B' or 'E' or 'F' or 'G' or 'H' => DependentSources,
            'S' or 'W' => ControlledSwitches,
            'T' or 'O' or 'U' => TransmissionLines,
            _ => Other,
        };
    }

    /// <summary>The category of a part, by what it is.</summary>
    public static string Of(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Category ?? definition.Kind switch
        {
            ComponentKind.Ground => Ground,
            ComponentKind.Element => OfPrefix(definition.SpicePrefix),
            _ => Other,
        };
    }
}
