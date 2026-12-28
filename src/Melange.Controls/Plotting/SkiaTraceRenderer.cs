using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace Melange.Controls.Plotting;

/// <summary><see cref="ITraceRenderer"/> on a Skia canvas (Avalonia's, GPU-backed, or an off-screen one).</summary>
public sealed class SkiaTraceRenderer : ITraceRenderer, IDisposable
{
    private static readonly SKPathEffect Dash = SKPathEffect.CreateDash([5, 4], 0);

    private readonly SKCanvas _canvas;
    private readonly SKPaint _stroke = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Bevel };
    private readonly SKPaint _fill = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKFont _font = new() { Subpixel = true, Edging = SKFontEdging.SubpixelAntialias };
    private readonly SKFont _boldFont = new(SKTypeface.FromFamilyName(null, SKFontStyle.Bold)) { Subpixel = true, Edging = SKFontEdging.SubpixelAntialias };
    private readonly SKPath _path = new();

    public SkiaTraceRenderer(SKCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        _canvas = canvas;
    }

    /// <summary>
    /// Places letters exactly rather than on whole pixels. For pictures, which are shown at any size; on screen whole pixels
    /// are sharper.
    /// </summary>
    public bool ExactText
    {
        init
        {
            foreach (var font in new[] { _font, _boldFont })
            {
                font.LinearMetrics = value;
                font.Hinting = value ? SKFontHinting.None : font.Hinting;
            }
        }
    }

    public void Clear(Color color) => _canvas.Clear(ToSkia(color));

    public void FillRectangle(Rect rect, Color color)
    {
        _fill.Color = ToSkia(color);
        _canvas.DrawRect(ToSkia(rect), _fill);
    }

    public void DrawRectangle(Rect rect, Color color, double thickness, bool dashed = false) =>
        _canvas.DrawRect(ToSkia(rect), Stroke(color, thickness, dashed));

    public void DrawLine(Point from, Point to, Color color, double thickness, bool dashed = false) =>
        _canvas.DrawLine((float)from.X, (float)from.Y, (float)to.X, (float)to.Y, Stroke(color, thickness, dashed));

    public void DrawPolyline(ReadOnlySpan<float> points, Color color, double thickness, bool dashed = false, bool antialias = true)
    {
        _path.Rewind();
        var penDown = false;
        for (var i = 0; i + 1 < points.Length; i += 2)
        {
            float x = points[i], y = points[i + 1];
            if (float.IsNaN(x) || float.IsNaN(y))
            {
                penDown = false;
                continue;
            }

            if (penDown)
            {
                _path.LineTo(x, y);
            }
            else
            {
                _path.MoveTo(x, y);
                penDown = true;
            }
        }

        var stroke = Stroke(color, thickness, dashed);
        stroke.IsAntialias = antialias;
        _canvas.DrawPath(_path, stroke);
        stroke.IsAntialias = true;
    }

    public void FillPolygon(ReadOnlySpan<float> points, Color color)
    {
        if (points.Length < 6)
        {
            return;
        }

        _path.Rewind();
        _path.MoveTo(points[0], points[1]);
        for (var i = 2; i + 1 < points.Length; i += 2)
        {
            _path.LineTo(points[i], points[i + 1]);
        }

        _path.Close();
        _fill.Color = ToSkia(color);
        _canvas.DrawPath(_path, _fill);
    }

    public void DrawText(string text, Point at, TextAnchor anchor, Color color, double size, bool bold = false)
    {
        var font = bold ? _boldFont : _font;
        font.Size = (float)size;
        var width = font.MeasureText(text);
        var metrics = font.Metrics;
        var x = anchor switch
        {
            TextAnchor.TopCenter or TextAnchor.BottomCenter => at.X - (width / 2),
            TextAnchor.TopRight or TextAnchor.MiddleRight => at.X - width,
            _ => at.X,
        };
        var y = anchor switch
        {
            TextAnchor.TopLeft or TextAnchor.TopCenter or TextAnchor.TopRight => at.Y - metrics.Ascent,
            TextAnchor.BottomCenter => at.Y - metrics.Descent,
            _ => at.Y - ((metrics.Ascent + metrics.Descent) / 2),
        };
        _fill.Color = ToSkia(color);
        _canvas.DrawText(text, (float)x, (float)y, SKTextAlign.Left, font, _fill);
    }

    public Size MeasureText(string text, double size)
    {
        _font.Size = (float)size;
        var metrics = _font.Metrics;
        return new Size(_font.MeasureText(text), metrics.Descent - metrics.Ascent);
    }

    public void PushClip(Rect rect)
    {
        _canvas.Save();
        _canvas.ClipRect(ToSkia(rect), SKClipOperation.Intersect, antialias: false);
    }

    public void PopClip() => _canvas.Restore();

    public void Dispose()
    {
        _stroke.Dispose();
        _fill.Dispose();
        _font.Dispose();
        _boldFont.Dispose();
        _path.Dispose();
    }

    private SKPaint Stroke(Color color, double thickness, bool dashed)
    {
        _stroke.Color = ToSkia(color);
        _stroke.StrokeWidth = (float)thickness;
        _stroke.PathEffect = dashed ? Dash : null;
        return _stroke;
    }

    private static SKColor ToSkia(Color color) => new(color.R, color.G, color.B, color.A);

    private static SKRect ToSkia(Rect rect) => new((float)rect.Left, (float)rect.Top, (float)rect.Right, (float)rect.Bottom);
}
