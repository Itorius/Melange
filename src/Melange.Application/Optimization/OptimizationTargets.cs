using System.Collections.Immutable;
using Melange.Library;
using Melange.Schematic;

namespace Melange.Application.Optimization;

/// <summary>What of a schematic the optimizer can change.</summary>
public static class OptimizationTargets
{
    /// <summary>The names a <see cref="Melange.Analysis.OptimizationVariable"/> can have: parts with a number for their value, then the parameters of the top sheets.</summary>
    public static ImmutableArray<string> Names(SchematicDocument schematic, IComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        return TunedCircuit.Names(schematic, catalog);
    }
}
