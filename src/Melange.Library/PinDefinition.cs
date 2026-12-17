using Melange.Core.Geometry;

namespace Melange.Library;

/// <summary>A pin of a component's symbol: its name and position relative to the symbol origin (at R0).</summary>
public sealed record PinDefinition(string Name, GridPoint Position);
