namespace Melange.Controls.Plotting;

/// <summary>The visible span of an axis, in data units, <see cref="Min"/> &lt; <see cref="Max"/>.</summary>
public readonly record struct AxisRange
{
    public AxisRange(double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max))
        {
            throw new ArgumentOutOfRangeException(nameof(min), $"An axis range must be finite, not [{min}, {max}].");
        }

        if (max < min)
        {
            (min, max) = (max, min);
        }

        if (max == min)
        {
            // A flat trace: show it in the middle of a small range around its value.
            var half = min == 0 ? 1 : Math.Abs(min) * 0.1;
            (min, max) = (min - half, max + half);
        }

        Min = min;
        Max = max;
    }

    public double Min { get; }

    public double Max { get; }

    public double Span => Max - Min;

    public bool Contains(double value) => value >= Min && value <= Max;

    /// <summary>Zooms by <paramref name="factor"/> (below 1 zooms in) keeping <paramref name="anchor"/> in place.</summary>
    public AxisRange Zoom(double factor, double anchor) =>
        new(anchor - ((anchor - Min) * factor), anchor + ((Max - anchor) * factor));

    public AxisRange Shift(double delta) => new(Min + delta, Max + delta);

    /// <summary>Adds <paramref name="fraction"/> of the span on both sides.</summary>
    public AxisRange Pad(double fraction) => new(Min - (Span * fraction), Max + (Span * fraction));

    public override string ToString() => $"[{Min:G6}, {Max:G6}]";
}
