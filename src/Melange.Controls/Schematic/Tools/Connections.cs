using Melange.Core.Geometry;
using Melange.Schematic;

namespace Melange.Controls.Schematic.Tools;

/// <summary>What a wire drawn to a point would connect to there.</summary>
public enum ConnectionKind
{
    None,
    Pin,
    WireEnd,

    /// <summary>The inside of a wire: ending there makes a T-junction.</summary>
    WireInterior,
    Label,
}

/// <summary>Finds what sits at a grid point, for the wire tool's targets.</summary>
public static class Connections
{
    public static ConnectionKind At(ISchematicToolHost host, GridPoint point)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Sheet is not { } sheet || host.Index is not { } index)
        {
            return ConnectionKind.None;
        }

        var best = ConnectionKind.None;
        foreach (var id in index.HitTest(point, 0))
        {
            switch (sheet.Find(id))
            {
                case ComponentInstance component when host.Pins.Resolve(component) is { } pins &&
                                                      pins.Pins.Any(p => component.Orientation.Apply(p.Offset) + component.Position == point):
                    return ConnectionKind.Pin;
                case Wire wire when wire.Segment.HasEndpoint(point):
                    best = ConnectionKind.WireEnd;
                    break;
                case Wire wire when wire.Segment.Contains(point) && best == ConnectionKind.None:
                    best = ConnectionKind.WireInterior;
                    break;
                case NetLabel label when label.Anchor == point && best == ConnectionKind.None:
                    best = ConnectionKind.Label;
                    break;
                case Port port when port.Anchor == point && best == ConnectionKind.None:
                    best = ConnectionKind.Label;
                    break;
                case BusTap tap when tap.NetEnd == point && best == ConnectionKind.None:
                    best = ConnectionKind.Label;
                    break;
            }
        }

        return best;
    }
}
