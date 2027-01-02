using Melange.Core.Geometry;
using Melange.Library.Symbols;
using Melange.Schematic;
using SkiaSharp;
using TextAlignment = Melange.Library.Symbols.TextAlignment;

namespace Melange.Controls.Schematic;

/// <summary>Where the words of labels, text and directives are drawn, so that a click on them finds the object.</summary>
internal static class SheetWords
{
    /// <summary>
    /// Where a net label's name is drawn: a little off its anchor, so that it stands clear of the wire it names.
    /// The point is the middle of the name's height, at its start, middle or end as the alignment says.
    /// </summary>
    public static (GridPoint At, TextAlignment Alignment) PlaceOf(NetLabel label)
    {
        var offset = new GridPoint(4 * label.Side.X, 8 * label.Side.Y);
        return (label.Anchor + (label.Vertical ? Orientation.R270.Apply(offset) : offset), label.Side.X switch
        {
            > 0 => TextAlignment.Left,
            0 => TextAlignment.Center,
            _ => TextAlignment.Right,
        });
    }

    /// <summary>Where the numbers of a bus tap go: over the start of its wire, or beside a wire that goes up or down.</summary>
    public static (GridPoint At, TextAlignment Alignment) PlaceOf(BusTap tap, Sheet sheet)
    {
        var (x, y) = (Math.Sign(tap.NetEnd.X - tap.BusEnd.X), Math.Sign(tap.NetEnd.Y - tap.BusEnd.Y));
        x = x == 0 ? 1 : x;
        var isUpright = sheet.Wires.Any(w => w.Segment.IsVertical && w.Segment.HasEndpoint(tap.NetEnd));
        return (tap.NetEnd + (isUpright ? new GridPoint(6 * x, 8 * y) : new GridPoint(4 * x, -8)), x > 0 ? TextAlignment.Left : TextAlignment.Right);
    }

    /// <summary>The lines of a text; an imported comment can have several.</summary>
    public static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>The box around the object's words, or null when it has none.</summary>
    public static GridRect? BoundsOf(SheetObject item) => item switch
    {
        NetLabel label => AroundLabel(label),
        TextItem text => Around(text.Anchor, Lines(text.Text)),
        Directive directive => Around(directive.Anchor, Lines(directive.Text)),
        _ => null,
    };

    private static GridRect? AroundLabel(NetLabel label)
    {
        if (Around(GridPoint.Origin, [label.Name]) is not { } box)
        {
            return null;
        }

        var (at, alignment) = PlaceOf(label);
        var start = alignment switch
        {
            TextAlignment.Left => 0,
            TextAlignment.Center => -box.Width / 2,
            _ => -box.Width,
        };
        GridPoint a = new(start, box.Min.Y), b = new(start + (int)box.Width, box.Max.Y);
        return label.Vertical
            ? new GridRect(at + Orientation.R270.Apply(a), at + Orientation.R270.Apply(b))
            : new GridRect(at + a, at + b);
    }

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
