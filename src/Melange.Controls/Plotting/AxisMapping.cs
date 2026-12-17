namespace Melange.Controls.Plotting;

/// <summary>
/// Maps an axis range onto a pixel span: <see cref="AxisRange.Min"/> to <c>pixelAtMin</c>,
/// <see cref="AxisRange.Max"/> to <c>pixelAtMax</c> (the y axis runs upwards, so it maps Min to the
/// bottom). A logarithmic mapping spaces decades evenly; it falls back to linear when the range
/// is not positive.
/// </summary>
public readonly struct AxisMapping
{
    private readonly double _lo;
    private readonly double _scale;

    public AxisMapping(AxisRange range, double pixelAtMin, double pixelAtMax, bool logarithmic = false)
    {
        Range = range;
        PixelAtMin = pixelAtMin;
        PixelAtMax = pixelAtMax;
        IsLogarithmic = logarithmic && range.Min > 0;
        _lo = Transform(range.Min);
        _scale = (pixelAtMax - pixelAtMin) / (Transform(range.Max) - _lo);
    }

    public AxisRange Range { get; }

    public double PixelAtMin { get; }

    public double PixelAtMax { get; }

    public bool IsLogarithmic { get; }

    /// <summary>The pixel of a value; values at or below zero on a log axis map to NaN.</summary>
    public double ToPixel(double value) =>
        IsLogarithmic && value <= 0 ? double.NaN : PixelAtMin + ((Transform(value) - _lo) * _scale);

    public double FromPixel(double pixel)
    {
        var t = _lo + ((pixel - PixelAtMin) / _scale);

        // Far outside the range a log axis would overflow: stay finite (the view limits stop there).
        return IsLogarithmic ? Math.Pow(10, Math.Clamp(t, -300, 300)) : t;
    }

    /// <summary>The range the pixel span would show after moving it by <paramref name="pixels"/> (panning).</summary>
    public AxisRange Pan(double pixels) => new(FromPixel(PixelAtMin - pixels), FromPixel(PixelAtMax - pixels));

    /// <summary>The range after zooming by <paramref name="factor"/> (below 1 zooms in) around the pixel <paramref name="anchor"/>.</summary>
    public AxisRange Zoom(double factor, double anchor) =>
        new(FromPixel(anchor - ((anchor - PixelAtMin) * factor)), FromPixel(anchor + ((PixelAtMax - anchor) * factor)));

    private double Transform(double value) => IsLogarithmic ? Math.Log10(value) : value;
}
