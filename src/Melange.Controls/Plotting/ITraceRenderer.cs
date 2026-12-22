using Avalonia;
using Avalonia.Media;

namespace Melange.Controls.Plotting;

public enum TextAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    MiddleRight,
    BottomCenter,
}

/// <summary>
/// The drawing primitives the plot needs. The window draws through Skia; the same plot code can
/// later render headless images (docs/architecture/06-results.md, "Rendering and GPU acceleration").
/// Coordinates are in device-independent pixels.
/// </summary>
public interface ITraceRenderer
{
    void Clear(Color color);

    void FillRectangle(Rect rect, Color color);

    void DrawRectangle(Rect rect, Color color, double thickness, bool dashed = false);

    void DrawLine(Point from, Point to, Color color, double thickness, bool dashed = false);

    /// <summary>A polyline through (x0, y0, x1, y1, ...); a NaN coordinate breaks the line.</summary>
    void DrawPolyline(ReadOnlySpan<float> points, Color color, double thickness, bool dashed = false, bool antialias = true);

    /// <summary>Fills the polygon with the corners (x0, y0, x1, y1, ...).</summary>
    void FillPolygon(ReadOnlySpan<float> points, Color color);

    void DrawText(string text, Point at, TextAnchor anchor, Color color, double size, bool bold = false);

    Size MeasureText(string text, double size);

    void PushClip(Rect rect);

    void PopClip();
}
