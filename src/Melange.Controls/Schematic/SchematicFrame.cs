using Avalonia;
using Avalonia.Media;
using Melange.Core.Geometry;
using Melange.Library.Symbols;
using TextAlignment = Melange.Library.Symbols.TextAlignment;

namespace Melange.Controls.Schematic;

/// <summary>
/// Text at a sheet point, already turned upright. Text of a part that another covers is drawn with its part's
/// <paramref name="Layer"/>, under the next one; all other text (null) is drawn over the parts and wires.
/// </summary>
internal sealed record FrameText(GridPoint Anchor, string Text, TextAlignment Alignment, bool Vertical, int Size, Color Color, bool Overline = false, int? Layer = null);

/// <summary>A placed symbol: its graphics come from a cached picture; its text is drawn per instance.</summary>
internal sealed record FrameSymbol(SymbolDefinition Symbol, GridPoint Position, Orientation Orientation, Color Color, int Layer = 0);

/// <summary>A component whose symbol is missing: a box where it would be, with its definition's pins marked.</summary>
internal sealed record FramePlaceholder(GridRect Bounds, Color Color, IReadOnlyList<GridPoint> Pins, int Layer = 0);

/// <summary>The marker of an unconnected pin on a part that another covers, drawn with its part's layer.</summary>
internal sealed record FrameCoveredMarker(GridPoint At, int Layer);

internal sealed record FrameWire(GridPoint A, GridPoint B, Color Color, bool IsBus = false);

/// <summary>The dot of a coupled inductor.</summary>
internal sealed record FrameDot(GridPoint At, Color Color);

/// <summary>A problem badge at the top right of a part: an error or a warning the Problems pane lists.</summary>
internal sealed record FrameBadge(GridPoint At, Color Color);

/// <summary>
/// Everything one frame of the canvas draws, computed on the UI thread from the visible objects
/// and painted on the render thread. Immutable once built.
/// </summary>
internal sealed record SchematicFrame(
    Size Size,
    SheetView View,
    SchematicTheme Theme,
    int GridStep,
    IReadOnlyList<FrameWire> Wires,
    IReadOnlyList<FrameSymbol> Symbols,
    IReadOnlyList<FramePlaceholder> Placeholders,
    IReadOnlyList<FrameText> Texts,
    IReadOnlyList<GridPoint> Junctions,
    IReadOnlyList<GridPoint> Markers)
{
    /// <summary>The selection rectangle being dragged out, drawn over everything.</summary>
    public Tools.SelectionBox? SelectionBox { get; init; }

    /// <summary>Markers of covered parts; those in <see cref="Markers"/> are drawn over everything.</summary>
    public IReadOnlyList<FrameCoveredMarker> CoveredMarkers { get; init; } = [];

    /// <summary>How many layers the parts are drawn in: one, unless parts overlap (<see cref="PartStack"/>).</summary>
    public int LayerCount => 1 + Math.Max(Symbols.Select(s => s.Layer).DefaultIfEmpty().Max(), Placeholders.Select(p => p.Layer).DefaultIfEmpty().Max());

    /// <summary>Problem badges on parts with errors or warnings.</summary>
    public IReadOnlyList<FrameBadge> Badges { get; init; } = [];

    /// <summary>The dots at the first pin of coupled inductors, which say which way they are coupled.</summary>
    public IReadOnlyList<FrameDot> Dots { get; init; } = [];

    /// <summary>The radius of a coupled inductor's dot.</summary>
    public const double DotRadius = 2.5;

    /// <summary>Text is drawn at least this high, in pixels; 0 leaves out text smaller than <see cref="MinTextPixels"/> instead.</summary>
    public double MinTextHeight { get; init; }

    /// <summary><see cref="MinTextHeight"/> in a part preview.</summary>
    public const double PreviewTextPixels = 10;

    /// <summary>A badge's radius in base units; on screen never smaller than <see cref="MinBadgePixels"/>.</summary>
    public const double BadgeRadius = 7;

    public const double MinBadgePixels = 6;

    /// <summary>The connection point the next click will make, ringed in the highlight colour.</summary>
    public GridPoint? Target { get; init; }

    public const double TargetRadius = 6;

    /// <summary>Frame timings to show in the corner (the frame-time overlay); null for none.</summary>
    public string? Stats { get; init; }

    /// <summary>Line widths in base units; on screen never thinner than one pixel.</summary>
    public const double WireWidth = 2;

    public const double BusWidth = 5;

    public const double SymbolWidth = 1.5;

    public const double JunctionRadius = 3.5;

    public const double MarkerSize = 3;

    /// <summary>At this zoom and below, symbols are drawn from cached images (sprites) rather than their paths.</summary>
    public const double MaxSpriteZoom = 0.5;

    /// <summary>From one line of a text to the next, in base units.</summary>
    public const int LineHeight = 24;

    /// <summary>Text smaller than this on screen, in pixels, is not drawn.</summary>
    public const double MinTextPixels = 5;

    /// <summary>The smallest grid spacing, in pixels, at which grid dots are drawn.</summary>
    public const double MinGridPixels = 8;

    /// <summary>The grid step to draw: the snap step, or a multiple of 4 of it while dots would be closer than <see cref="MinGridPixels"/>.</summary>
    public static int GridStepFor(double zoom, int snap = 16)
    {
        long step = snap;
        while (step * zoom < MinGridPixels && step < 1 << 24)
        {
            step *= 4;
        }

        return (int)step;
    }
}
