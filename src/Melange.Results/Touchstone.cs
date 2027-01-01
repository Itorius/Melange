using System.Globalization;
using System.Numerics;
using System.Text;

namespace Melange.Results;

/// <summary>
/// Writes S-parameters as a Touchstone file, version 1 (<c>.s1p</c>, <c>.s2p</c>, ...), which network analysers and other RF programs
/// read: real and imaginary parts over the frequency in Hz. The format has one reference impedance for all ports, so the parameters of
/// ports with different ones are converted to that of port 1. For two ports with one impedance, the noise parameters follow when they were simulated.
/// </summary>
public static class Touchstone
{
    /// <summary>What is used when the results do not say the impedance of the ports.</summary>
    public const double DefaultImpedance = 50;

    private const int PairsPerLine = 4;

    /// <summary>The file extension for results of this many ports: <c>.s2p</c>.</summary>
    public static string Extension(int ports) => string.Create(CultureInfo.InvariantCulture, $".s{ports}p");

    /// <param name="output">Where to write; it stays open.</param>
    /// <param name="dataset">The results.</param>
    /// <param name="step">The index of the step to write; a file holds one.</param>
    /// <param name="comments">Lines for the top of the file.</param>
    /// <exception cref="InvalidOperationException">The results have no S-parameters.</exception>
    public static void Write(Stream output, Dataset dataset, int step = 0, IEnumerable<string>? comments = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(dataset);
        var plot = PlotOf(dataset) ?? throw new InvalidOperationException("These results have no S-parameters.");
        var ports = SParameterVectors.PortCount(plot);
        double[] own = [.. Enumerable.Range(0, ports).Select(i => i < dataset.PortImpedances.Count ? dataset.PortImpedances[i] : DefaultImpedance)];
        var reference = own[0];
        var isMixed = own.Any(z => z != reference);

        using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        foreach (var comment in comments ?? [])
        {
            // Programs expect ASCII, and a comment ends with the line.
            writer.WriteLine("! " + string.Concat(comment.ReplaceLineEndings(" ").Select(c => char.IsAscii(c) ? c : '?')));
        }

        if (isMixed)
        {
            writer.WriteLine($"! Converted to {Text(reference)} ohm; the ports have {string.Join(", ", own.Select(Text))} ohm");
        }

        writer.WriteLine($"# HZ S RI R {Text(reference)}");
        var vectors = new ResultVector[ports, ports];
        for (var to = 0; to < ports; to++)
        {
            for (var from = 0; from < ports; from++)
            {
                vectors[to, from] = plot.Find(SParameterVectors.Name('S', to + 1, from + 1)) ?? throw new InvalidOperationException($"These results have no {SParameterVectors.Name('S', to + 1, from + 1)}.");
            }
        }

        var range = plot.Steps[step];
        for (var i = range.Start; i < range.Start + range.Count; i++)
        {
            var s = new Complex[ports, ports];
            for (var to = 0; to < ports; to++)
            {
                for (var from = 0; from < ports; from++)
                {
                    s[to, from] = vectors[to, from].GetComplex(i);
                }
            }

            WritePoint(writer, plot.Scale![i], isMixed ? Renormalise(s, own, reference) : s);
        }

        if (ports == 2 && !isMixed)
        {
            WriteNoise(writer, dataset, plot, step, reference);
        }
    }

    /// <summary>The plot with S-parameters in results; null when there is none.</summary>
    public static Plot? PlotOf(Dataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        return dataset.Plots.FirstOrDefault(p => p.Scale is not null && SParameterVectors.PortCount(p) > 0);
    }

    private static void WritePoint(StreamWriter writer, double frequency, Complex[,] s)
    {
        var ports = s.GetLength(0);
        writer.Write(Text(frequency));
        if (ports == 2)
        {
            // By exception, the format has those of two ports by column.
            writer.WriteLine($" {Pair(s[0, 0])} {Pair(s[1, 0])} {Pair(s[0, 1])} {Pair(s[1, 1])}");
            return;
        }

        for (var to = 0; to < ports; to++)
        {
            for (var from = 0; from < ports; from++)
            {
                // A row starts a line, and has no more than four to a line.
                if (from % PairsPerLine == 0 && (to > 0 || from > 0))
                {
                    writer.WriteLine();
                }

                writer.Write(" " + Pair(s[to, from]));
            }
        }

        writer.WriteLine();
    }

    /// <summary>The frequency, the lowest noise figure in dB, the source reflection for it as magnitude and angle, and the noise resistance over the reference.</summary>
    private static void WriteNoise(StreamWriter writer, Dataset dataset, Plot plot, int step, double reference)
    {
        var noise = dataset.Plots.FirstOrDefault(p => p.Find(SParameterVectors.MinimumNoiseFigure) is not null);
        if (noise?.Find(SParameterVectors.MinimumNoiseFigure) is not { } minimum || noise.Find(SParameterVectors.NoiseResistance) is not { } resistance
            || plot.Find(SParameterVectors.OptimumSource) is not { } optimum || step >= noise.Steps.Count)
        {
            return;
        }

        var hasHeader = false;
        var (range, other) = (plot.Steps[step], noise.Steps[step]);
        for (var i = 0; i < Math.Min(range.Count, other.Count); i++)
        {
            // ngspice has no numbers for a circuit without noise.
            var source = optimum.GetComplex(range.Start + i);
            if (!Complex.IsFinite(source) || !double.IsFinite(minimum[other.Start + i]) || !double.IsFinite(resistance[other.Start + i]))
            {
                continue;
            }

            if (!hasHeader)
            {
                hasHeader = true;
                writer.WriteLine("! Noise: frequency, lowest noise figure in dB, best source reflection (magnitude, angle), noise resistance / R");
            }

            writer.WriteLine($"{Text(plot.Scale![range.Start + i])} {Text(minimum[other.Start + i])} {Text(source.Magnitude)} {Text(source.Phase * 180 / Math.PI)} {Text(resistance[other.Start + i] / reference)}");
        }
    }

    /// <summary>
    /// S-parameters for another impedance at the ports. With V = √z (a + b) and I = (a - b) / √z at each port, the waves for the impedance R
    /// are a' = p a + q b and b' = q a + p b, where p and q are (z ± R) / (2 √(z R)). So S' = (Q + P S) (P + Q S)⁻¹.
    /// </summary>
    internal static Complex[,] Renormalise(Complex[,] s, double[] from, double to)
    {
        var n = from.Length;
        var (top, bottom) = (new Complex[n, n], new Complex[n, n]);
        for (var i = 0; i < n; i++)
        {
            var root = 2 * Math.Sqrt(from[i] * to);
            var (p, q) = ((from[i] + to) / root, (from[i] - to) / root);
            for (var j = 0; j < n; j++)
            {
                top[i, j] = (p * s[i, j]) + (i == j ? q : 0);
                bottom[i, j] = (q * s[i, j]) + (i == j ? p : 0);
            }
        }

        // X such that X * bottom = top, by elimination on the columns.
        for (var k = 0; k < n; k++)
        {
            var pivot = Enumerable.Range(k, n - k).MaxBy(c => bottom[k, c].Magnitude);
            var by = bottom[k, pivot];
            for (var r = 0; r < n; r++)
            {
                (bottom[r, k], bottom[r, pivot]) = (bottom[r, pivot], bottom[r, k]);
                (top[r, k], top[r, pivot]) = (top[r, pivot], top[r, k]);
                bottom[r, k] /= by;
                top[r, k] /= by;
            }

            foreach (var c in Enumerable.Range(0, n).Where(c => c != k))
            {
                var factor = bottom[k, c];
                for (var r = 0; r < n; r++)
                {
                    bottom[r, c] -= factor * bottom[r, k];
                    top[r, c] -= factor * top[r, k];
                }
            }
        }

        return top;
    }

    private static string Pair(Complex value) => $"{Text(value.Real)} {Text(value.Imaginary)}";

    private static string Text(double value) => value.ToString("G10", CultureInfo.InvariantCulture);
}
