using System.Collections.Immutable;
using Melange.Core.Geometry;

namespace Melange.Library.Symbols;

/// <summary>How a line or outline is stroked. The values follow LTspice's line styles 0 to 4.</summary>
public enum LineStyle
{
    Solid,
    Dash,
    Dot,
    DashDot,
    DashDotDot,
}

/// <summary>
/// Where a text sits relative to its anchor, as in LTspice: <c>Left</c> puts the anchor at the
/// start of the text, <c>Top</c> puts it above the text's centre, and so on.
/// </summary>
public enum TextAlignment
{
    Left,
    Center,
    Right,
    Top,
    Bottom,
}

/// <summary>
/// One drawing primitive of a symbol, in grid base units relative to the symbol origin at
/// <c>R0</c>. The canvas transforms primitives with the instance's orientation; text is turned
/// so that it always reads left to right or bottom to top.
/// </summary>
public abstract record SymbolPrimitive
{
    /// <summary>Points that bound the primitive, used for the symbol's bounds.</summary>
    public abstract IEnumerable<GridPoint> Extent { get; }
}

/// <summary>A straight line.</summary>
public sealed record SymbolLine(GridPoint A, GridPoint B, LineStyle Style = LineStyle.Solid) : SymbolPrimitive
{
    public override IEnumerable<GridPoint> Extent => [A, B];
}

/// <summary>A rectangle between two opposite corners.</summary>
public sealed record SymbolRect(GridPoint A, GridPoint B, bool Filled = false, LineStyle Style = LineStyle.Solid) : SymbolPrimitive
{
    public override IEnumerable<GridPoint> Extent => [A, B];
}

/// <summary>An ellipse (a circle when the box is square) inscribed in the box between two opposite corners.</summary>
public sealed record SymbolEllipse(GridPoint A, GridPoint B, bool Filled = false, LineStyle Style = LineStyle.Solid) : SymbolPrimitive
{
    public override IEnumerable<GridPoint> Extent => [A, B];
}

/// <summary>
/// Part of the ellipse inscribed in the box between <see cref="A"/> and <see cref="B"/>. It runs
/// counter-clockwise on screen from the ray towards <see cref="Start"/> to the ray towards
/// <see cref="End"/>, both taken from the centre of the box, as LTspice's <c>ARC</c> does. The
/// start and end points only give directions; they need not lie on the ellipse.
/// </summary>
public sealed record SymbolArc(GridPoint A, GridPoint B, GridPoint Start, GridPoint End, LineStyle Style = LineStyle.Solid) : SymbolPrimitive
{
    // The whole box, which is a safe if loose bound for any part of the ellipse.
    public override IEnumerable<GridPoint> Extent => [A, B];
}

/// <summary>Connected straight lines through the points, optionally closed into a polygon and filled.</summary>
public sealed record SymbolPolygon : SymbolPrimitive
{
    public SymbolPolygon(ImmutableArray<GridPoint> points, bool closed = false, bool filled = false, LineStyle style = LineStyle.Solid)
    {
        if (points.IsDefault || points.Length < 2)
        {
            throw new ArgumentException("A polygon needs at least two points.", nameof(points));
        }

        if (filled && !closed)
        {
            throw new ArgumentException("Only a closed polygon can be filled.", nameof(filled));
        }

        Points = points;
        Closed = closed;
        Filled = filled;
        Style = style;
    }

    public ImmutableArray<GridPoint> Points { get; }

    public bool Closed { get; }

    public bool Filled { get; }

    public LineStyle Style { get; }

    public override IEnumerable<GridPoint> Extent => Points;

    // Records compare arrays by reference; symbols are compared in tests, so compare the points.
    public bool Equals(SymbolPolygon? other) =>
        other is not null && Points.SequenceEqual(other.Points) && Closed == other.Closed && Filled == other.Filled && Style == other.Style;

    public override int GetHashCode() => HashCode.Combine(Points.Length, Closed, Filled, Style);
}

/// <summary>Fixed text drawn on the symbol.</summary>
/// <param name="Anchor">The point the text is aligned to.</param>
/// <param name="Text">The text, on one line.</param>
/// <param name="Alignment">Where the text sits relative to the anchor.</param>
/// <param name="Vertical">Whether the text reads bottom to top.</param>
/// <param name="Size">The text height in grid base units.</param>
/// <param name="Overline">Whether a line is drawn over the text, as for the name of an active-low pin.</param>
public sealed record SymbolText(GridPoint Anchor, string Text, TextAlignment Alignment = TextAlignment.Left, bool Vertical = false, int Size = SymbolText.DefaultSize, bool Overline = false) : SymbolPrimitive
{
    /// <summary>One snap step.</summary>
    public const int DefaultSize = 16;

    public override IEnumerable<GridPoint> Extent => [Anchor];
}

/// <summary>
/// Where an instance's own text is shown: its designator, its value or another parameter.
/// The canvas fills in the instance's text and may let the user move it per instance.
/// </summary>
/// <param name="Anchor">The point the text is aligned to.</param>
/// <param name="Field">The field shown: <see cref="Designator"/>, or a parameter name such as <c>value</c>.</param>
/// <param name="Alignment">Where the text sits relative to the anchor.</param>
/// <param name="Vertical">Whether the text reads bottom to top.</param>
/// <param name="Size">The text height in grid base units.</param>
public sealed record SymbolField(GridPoint Anchor, string Field, TextAlignment Alignment = TextAlignment.Left, bool Vertical = false, int Size = SymbolText.DefaultSize) : SymbolPrimitive
{
    /// <summary>The field name of the instance's designator.</summary>
    public const string Designator = "designator";

    public override IEnumerable<GridPoint> Extent => [Anchor];
}
