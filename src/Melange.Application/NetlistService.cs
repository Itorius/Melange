using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;

namespace Melange.Application;

/// <summary>A netlist for one profile and dialect, with everything found while making it.</summary>
public sealed record NetlistResult(NetlistArtifact Artifact, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError);
}

/// <summary>Turns a schematic and a profile into netlist text for one simulator dialect.</summary>
public sealed class NetlistService(IComponentCatalog catalog)
{
    private readonly Elaborator _elaborator = new(catalog);

    /// <summary>The parts it knows.</summary>
    public IComponentCatalog Catalog { get; } = catalog;

    public NetlistResult Netlist(SchematicDocument schematic, SimulationProfile profile, INetlistDialect dialect, string title)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        var elaborated = _elaborator.Elaborate(schematic, profile, title, dialect);
        var artifact = dialect.Write(elaborated.Document);
        return new NetlistResult(artifact, [.. elaborated.Diagnostics, .. artifact.Diagnostics]);
    }
}
