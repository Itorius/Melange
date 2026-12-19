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

    /// <summary>The simulator to use when the user does not pick one, such as <c>ltspice</c>.</summary>
    public string? PreferredSimulator { get; init; }

    /// <summary>Each sheet's file, relative to the project folder with <c>/</c> separators. Sheets without one get a path on save.</summary>
    public ImmutableDictionary<ObjectId, string> SheetPaths { get; init; } = ImmutableDictionary<ObjectId, string>.Empty;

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
