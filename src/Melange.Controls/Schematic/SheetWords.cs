using Melange.Core.Geometry;
using Melange.Library.Symbols;
using Melange.Schematic;
using SkiaSharp;

namespace Melange.Controls.Schematic;

/// <summary>Where the words of labels, text and directives are drawn, so that a click on them finds the object.</summary>
internal static class SheetWords
{
    /// <summary>Where a net label's name starts, from its anchor: just above the wire it names.</summary>
    public static readonly GridPoint LabelOffset = new(4, -8);

    /// <summary>The lines of a text; an imported comment can have several.</summary>
    public static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>The box around the object's words, or null when it has none.</summary>
    public static GridRect? BoundsOf(SheetObject item) => item switch
    {
        NetLabel label => Around(label.Anchor + LabelOffset, [label.Name]),
        TextItem text => Around(text.Anchor, Lines(text.Text)),
        Directive directive => Around(directive.Anchor, Lines(directive.Text)),
        _ => null,
    };

    private static GridRect? Around(GridPoint start, string[] lines)
    {
        // The same font as the painter's: text is drawn at 0.8 of its height, with capitals centred on the anchor.
        using var font = new SKFont { Subpixel = true, Size = SymbolText.DefaultSize * SchematicPainter.FontScale };
        var width = (int)Math.Ceiling(lines.Max(line => font.MeasureText(line)));
        if (width == 0)
        {
            return null;
        }

        var half = (int)Math.Ceiling(SchematicPainter.CapHeightOf(font.Metrics) / 2);
        return new GridRect(start + new GridPoint(0, -half), start + new GridPoint(width, half + ((lines.Length - 1) * SchematicFrame.LineHeight)));
    }
}
