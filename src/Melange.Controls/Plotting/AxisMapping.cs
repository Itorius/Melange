namespace Melange.Controls.Plotting;

/// <summary>
/// Maps an axis range onto a pixel span: <see cref="AxisRange.Min"/> to <paramref name="pixelAtMin"/>,
/// <see cref="AxisRange.Max"/> to <paramref name="pixelAtMax"/> (the y axis runs upwards, so it maps
/// Min to the bottom).
/// </summary>
public readonly struct AxisMapping(AxisRange range, double pixelAtMin, double pixelAtMax)
{
    private readonly double _scale = (pixelAtMax - pixelAtMin) / range.Span;

    public AxisRange Range { get; } = range;

    public double PixelAtMin { get; } = pixelAtMin;

    public double PixelAtMax { get; } = pixelAtMax;

    public double ToPixel(double value) => PixelAtMin + ((value - Range.Min) * _scale);

    public double FromPixel(double pixel) => Range.Min + ((pixel - PixelAtMin) / _scale);

    /// <summary>Data units per pixel (negative when the axis runs against the pixel direction).</summary>
    public double UnitsPerPixel => 1 / _scale;
}
