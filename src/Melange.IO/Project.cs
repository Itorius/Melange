using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core;
using Melange.Schematic;

namespace Melange.IO;

/// <summary>
/// A whole project as stored on disk: its schematic, simulation profiles and preferences,
/// plus where each sheet lives in the project folder.
/// </summary>
public sealed record Project(string Name)
{
    public SchematicDocument Schematic { get; init; } = SchematicDocument.Empty;

    public ImmutableList<SimulationProfile> Profiles { get; init; } = [];

    /// <summary>The profile picked to run, by name; null (or a name no profile has) means the first.</summary>
    public string? ActiveProfile { get; init; }

    /// <summary>How each profile's results were last plotted, by profile name (ignoring case).</summary>
    public ImmutableDictionary<string, PlotLayout> PlotLayouts { get; init; } = ImmutableDictionary.Create<string, PlotLayout>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The expressions with a name, such as <c>gain = V(out)/V(in)</c>, in order; every profile's plots can use them.</summary>
    public ImmutableList<NamedExpression> Expressions { get; init; } = [];

    /// <summary>
    /// Result files kept with the project besides its runs, as full paths. The project file has them relative to its
    /// folder where it can, so a project that moves with its files still finds them.
    /// </summary>
    public ImmutableList<string> ResultFiles { get; init; } = [];

    /// <summary>The simulator to use when the user does not pick one, such as <c>ltspice</c>.</summary>
    public string? PreferredSimulator { get; init; }

    /// <summary>Each sheet's file, relative to the project folder with <c>/</c> separators. Sheets without one get a path on save.</summary>
    public ImmutableDictionary<ObjectId, string> SheetPaths { get; init; } = ImmutableDictionary<ObjectId, string>.Empty;

    /// <summary>The file of the project's models, relative to the project folder with <c>/</c> separators; null until there are some to save.</summary>
    public string? ModelsPath { get; init; }

    /// <summary>The file of each of the project's own parts, by reference, relative to the project folder with <c>/</c> separators. Parts without one get a path on save.</summary>
    public ImmutableDictionary<string, string> PartPaths { get; init; } = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Properties the files had that this version does not understand.</summary>
    public PreservedJson Preserved { get; init; } = PreservedJson.Empty;

    /// <summary>
    /// The files were written by a newer version of Melange. Saving would write them in the older
    /// format and lose what this version does not understand, so <see cref="ProjectStore.Save"/> refuses.
    /// </summary>
    public bool IsReadOnly { get; init; }

    public SimulationProfile? FindProfile(string name) =>
        Profiles.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A formula over simulation results with a name to use it by.</summary>
/// <param name="Name">The name, unique in the project (ignoring case).</param>
/// <param name="Formula">The expression, as written.</param>
public sealed record NamedExpression(string Name, string Formula);
