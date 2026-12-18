using Melange.Core.Geometry;
using Melange.Library.Symbols;

namespace Melange.Controls.Schematic;

/// <summary>
/// Keeps symbol text readable when the symbol is turned: text reads left to right or bottom to
/// top, never upside down or mirrored. The anchor moves with the symbol, and the alignment is
/// turned with it so the text still sits on the same side of its anchor.
/// </summary>
public static class TextPlacement
{
    /// <summary>The alignment and direction of text drawn on a symbol placed with <paramref name="orientation"/>.</summary>
    public static (TextAlignment Alignment, bool Vertical) Resolve(TextAlignment alignment, bool vertical, Orientation orientation)
    {
        // In the symbol, text reads along r and its "down" is u; the alignment says which way the
        // text lies from its anchor.
        var r = vertical ? new GridPoint(0, -1) : new GridPoint(1, 0);
        var u = vertical ? new GridPoint(1, 0) : new GridPoint(0, 1);
        var offset = alignment switch
        {
            TextAlignment.Left => r,
            TextAlignment.Right => -r,
            TextAlignment.Top => u,
            TextAlignment.Bottom => -u,
            _ => GridPoint.Origin,
        };

        var reading = orientation.Apply(r);
        var turned = orientation.Apply(offset);
        var nowVertical = reading.X == 0;
        var R = nowVertical ? new GridPoint(0, -1) : new GridPoint(1, 0);
        var U = nowVertical ? new GridPoint(1, 0) : new GridPoint(0, 1);

        var result = turned == R ? TextAlignment.Left
            : turned == -R ? TextAlignment.Right
            : turned == U ? TextAlignment.Top
            : turned == -U ? TextAlignment.Bottom
            : TextAlignment.Center;
        return (result, nowVertical);
    }
}
