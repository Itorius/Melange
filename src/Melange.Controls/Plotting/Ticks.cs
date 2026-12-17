using System.Globalization;
using Melange.Core.Units;

namespace Melange.Controls.Plotting;

/// <summary>A tick: its value, whether it gets a label, and the precision its label needs.</summary>
public readonly record struct Tick(double Value, bool IsMajor, double Step);

/// <summary>Axis tick positions at "nice" steps (1, 2 or 5 times a power of ten) and their labels.</summary>
public static class Ticks
{
    /// <summary>A tick step that gives at most <paramref name="maxTicks"/> ticks over <paramref name="range"/>.</summary>
    public static double Step(AxisRange range, int maxTicks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTicks, 2);
        var raw = range.Span / (maxTicks - 1);
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var nice in (ReadOnlySpan<double>)[1, 2, 5, 10])
        {
            if (nice * power >= raw * (1 - 1e-9))
            {
                return nice * power;
            }
        }

        return 10 * power;
    }

    /// <summary>The multiples of <paramref name="step"/> inside the range; values within rounding of zero are zero.</summary>
    public static IReadOnlyList<double> Linear(AxisRange range, double step)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
        var first = Math.Ceiling((range.Min / step) - 1e-9);
        var last = Math.Floor((range.Max / step) + 1e-9);
        if (last - first > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(step), "Too many ticks for this range.");
        }

        var ticks = new List<double>();
        for (var k = first; k <= last; k++)
        {
            // k * step rounded to 15 digits, so 3 * 0.1 is 0.3 and not 0.30000000000000004.
            ticks.Add(k == 0 ? 0 : double.Parse((k * step).ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
        }

        return ticks;
    }

    /// <summary>
    /// Ticks for a logarithmic axis: the decades (labelled) and 2..9 times each decade (grid only).
    /// When fewer than two decades are visible the in-between ticks are labelled too; when even
    /// those are too few, linear ticks are used.
    /// </summary>
    public static IReadOnlyList<Tick> Logarithmic(AxisRange range, int maxLabels)
    {
        if (range.Min <= 0)
        {
            return LinearTicks(range, maxLabels);
        }

        var ticks = new List<Tick>();
        var first = (int)Math.Floor(Math.Log10(range.Min));
        var last = (int)Math.Ceiling(Math.Log10(range.Max));
        for (var decade = first; decade <= last; decade++)
        {
            var power = double.Parse($"1e{decade}", CultureInfo.InvariantCulture);
            for (var m = 1; m <= 9; m++)
            {
                var value = m * power;
                if (range.Contains(value))
                {
                    ticks.Add(new Tick(value, m == 1, power / 10));
                }
            }
        }

        var majors = ticks.Count(t => t.IsMajor);
        if (majors >= 2)
        {
            // Too many decades: label every second, fifth, ... one.
            var every = (int)Math.Ceiling(majors / (double)maxLabels);
            var k = 0;
            return [.. ticks.Select(t => t.IsMajor ? t with { IsMajor = k++ % every == 0 } : t)];
        }

        return ticks.Count >= 2 && ticks.Count <= maxLabels
            ? [.. ticks.Select(t => t with { IsMajor = true })]
            : LinearTicks(range, maxLabels);
    }

    private static List<Tick> LinearTicks(AxisRange range, int maxLabels)
    {
        var step = Step(range, Math.Max(2, maxLabels));
        return [.. Linear(range, step).Select(v => new Tick(v, true, step))];
    }

    /// <summary>
    /// The label of a tick: engineering notation with just enough digits to tell neighbouring
    /// ticks apart, and the unit (<c>200µs</c>, <c>1.25V</c>, <c>-20dB</c>).
    /// </summary>
    public static string Label(double value, double step, string unit = "")
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (value == 0)
        {
            return "0" + unit;
        }

        // Digits from the value's leading digit down to the step's.
        var digits = (int)Math.Floor(Math.Log10(Math.Abs(value))) - (int)Math.Floor(Math.Log10(step) + 1e-9) + 1;
        var text = EngineeringNotation.FormatDisplay(value, null, Math.Clamp(digits, 1, 15));
        return text + unit;
    }

    /// <summary>A power of ten well below the step, to round away floating-point noise.</summary>
    private static double Precision(double step) => Math.Pow(10, Math.Floor(Math.Log10(step)) - 6);
}
