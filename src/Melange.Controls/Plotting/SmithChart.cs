using System.Globalization;
using System.Numerics;
using Avalonia;
using Melange.Results;

namespace Melange.Controls.Plotting;

/// <summary>Turns a <see cref="NyquistPlot"/> into a Smith chart: reflections over a grid of the impedances they belong to.</summary>
/// <param name="PortImpedances">The impedances of the ports in ohms, in the order of their numbers; a missing one counts as 50 Ω.</param>
public sealed record SmithChart(IReadOnlyList<double> PortImpedances)
{
    /// <summary>The impedance at which a trace is 0; null for one that is no reflection, such as <c>S21</c>.</summary>
    public double? ReferenceOf(string trace) =>
        SParameterVectors.ReflectionPort(trace) is { } port ? PortImpedances.ElementAtOrDefault(port - 1) is > 0 and var z ? z : Touchstone.DefaultImpedance : null;

    /// <summary>The impedance that reflects <paramref name="reflection"/>; infinite for an open end.</summary>
    public static Complex ImpedanceOf(Complex reflection, double reference) => reference * (1 + reflection) / (1 - reflection);

    /// <summary>An impedance as text, such as <c>48.2 - j12.5 Ω</c>.</summary>
    internal static string Text(Complex impedance) => !Complex.IsFinite(impedance) || impedance.Magnitude > 1e9 ? "open"
        : $"{Number(impedance.Real, impedance)} {(impedance.Imaginary < 0 ? "-" : "+")} j{Number(Math.Abs(impedance.Imaginary), impedance)} Ω";

    /// <summary>Four digits, and 0 for a part that is nothing beside the other.</summary>
    private static string Number(double value, Complex whole) =>
        Math.Abs(value) < 1e-5 * whole.Magnitude ? "0" : value.ToString(Math.Abs(value) >= 1000 ? "0" : "G4", CultureInfo.InvariantCulture);
}

/// <summary>A label of the grid, in the middle of its place.</summary>
internal sealed record SmithLabel(Point At, string Text);

/// <summary>The grid of a Smith chart in pixels: arcs of constant resistance and reactance, as parts of the reference impedance.</summary>
internal sealed record SmithGrid(IReadOnlyList<float[]> Lines, IReadOnlyList<SmithLabel> Labels)
{
    private static readonly double[] Coarse = [0.2, 0.5, 1, 2, 5];
    private static readonly double[] Fine = [0.1, 0.2, 0.3, 0.5, 0.7, 1, 1.5, 2, 3, 5, 10, 20];

    /// <summary>The radius of the chart in pixels from which there is room for the finer grid.</summary>
    private const double FineFrom = 700;

    public static SmithGrid Of(AxisMapping x, AxisMapping y, Rect area)
    {
        var radius = Math.Abs(x.ToPixel(1) - x.ToPixel(0));
        if (radius < 20)
        {
            return new SmithGrid([], []);
        }

        var values = radius >= FineFrom ? Fine : Coarse;
        var corners = (int)Math.Clamp(Math.Ceiling(2 * Math.PI / Math.Sqrt(2 / radius)), 64, 5_000);
        var lines = new List<float[]> { NyquistPath.Of([-1, 1], false, x, y, area) };
        var labels = new List<SmithLabel> { new(At(new Complex(-1, 0), 12), "0"), new(At(new Complex(1, 0), 12), "∞") };
        foreach (var value in values)
        {
            // Resistance r is a circle through 1, and reactance x an arc from the rim to 1.
            var circle = Enumerable.Range(0, corners + 1).Select(i => (value + Complex.FromPolarCoordinates(1, 2 * Math.PI * i / corners)) / (1 + value)).ToArray();
            var arc = Enumerable.Range(0, corners + 1).Select(i => i == corners ? Complex.One : Reflection(new Complex(Math.Tan(Math.PI / 2 * i / corners), value))).ToArray();
            lines.AddRange([NyquistPath.Of(circle, false, x, y, area), NyquistPath.Of(arc, false, x, y, area), NyquistPath.Of(arc, true, x, y, area)]);

            var text = value.ToString(CultureInfo.InvariantCulture);
            labels.Add(new(At(Reflection(value)) + new Point(0, 9), text));
            labels.Add(new(At(Reflection(new Complex(0, value)), 14), $"j{text}"));
            labels.Add(new(At(Reflection(new Complex(0, -value)), 14), $"-j{text}"));
        }

        return new SmithGrid([.. lines.Where(l => l.Length > 0)], [.. labels.Where(l => area.Contains(l.At))]);

        static Complex Reflection(Complex z) => (z - 1) / (z + 1);

        // Moved away from the middle by some pixels.
        Point At(Complex value, double outwards = 0) => new(x.ToPixel(value.Real) + (outwards * value.Real), y.ToPixel(value.Imaginary) - (outwards * value.Imaginary));
    }
}
