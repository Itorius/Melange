using Avalonia;
using Avalonia.Media;
using Melange.Core.Geometry;
using Melange.Library.Symbols;
using TextAlignment = Melange.Library.Symbols.TextAlignment;

namespace Melange.Controls.Schematic;

/// <summary>Text at a sheet point, already turned upright.</summary>
internal sealed record FrameText(GridPoint Anchor, string Text, TextAlignment Alignment, bool Vertical, int Size, Color Color);

/// <summary>A placed symbol: its graphics come from a cached picture; its text is drawn per instance.</summary>
internal sealed record FrameSymbol(SymbolDefinition Symbol, GridPoint Position, Orientation Orientation, Color Color);

/// <summary>A component whose symbol is missing: a box where it would be, with its definition's pins marked.</summary>
internal sealed record FramePlaceholder(GridRect Bounds, Color Color, IReadOnlyList<GridPoint> Pins);

internal sealed record FrameWire(GridPoint A, GridPoint B, Color Color);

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

    /// <summary>The connection point the next click will make, ringed in the highlight colour.</summary>
    public GridPoint? Target { get; init; }

    public const double TargetRadius = 6;

    /// <summary>Frame timings to show in the corner (the frame-time overlay); null for none.</summary>
    public string? Stats { get; init; }

    /// <summary>Line widths in base units; on screen never thinner than one pixel.</summary>
    public const double WireWidth = 2;

    public const double SymbolWidth = 1.5;

    public const double JunctionRadius = 3.5;

    public const double MarkerSize = 3;

    /// <summary>At this zoom and below, symbols are drawn from cached images (sprites) rather than their paths.</summary>
    public const double MaxSpriteZoom = 0.5;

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
