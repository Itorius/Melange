namespace Melange.Results.Spectra;

/// <summary>
/// A stretch of one run of a waveform on an even time grid. Simulators choose their time steps as they go, and a Fourier
/// transform needs them even. Joining the points with straight lines would add distortion of its own, so this uses a
/// curve through them (modified Akima), which follows a sine closely and does not swing past the corners of a pulse.
/// </summary>
internal static class EvenSamples
{
    /// <summary>The samples of a run and their times, without points that do not move forward in time.</summary>
    public sealed record Waveform(double[] Time, double[] Value)
    {
        public double Start => Time[0];

        public double Stop => Time[^1];

        /// <summary>The number of simulated points between two times.</summary>
        public int CountIn(double start, double stop) => Index(stop) - Index(start) + 1;

        private int Index(double time)
        {
            var i = Array.BinarySearch(Time, time);
            return i >= 0 ? i : ~i;
        }
    }

    /// <summary>Reads one run; null when it has too few usable points.</summary>
    public static Waveform? Read(ResultVector time, ResultVector vector, StepRange step)
    {
        var t = time.ToArray(step.Start, step.Count);
        var y = vector.ToArray(step.Start, step.Count);
        var n = 0;
        for (var i = 0; i < t.Length; i++)
        {
            if (double.IsFinite(t[i]) && double.IsFinite(y[i]) && (n == 0 || t[i] > t[n - 1]))
            {
                (t[n], y[n]) = (t[i], y[i]);
                n++;
            }
        }

        return n < 4 ? null : new Waveform(t[..n], y[..n]);
    }

    /// <summary>The grid size for a stretch with this many simulated points: a power of two with some to spare.</summary>
    public static int SizeFor(int points) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(2L * points, MinSize, MaxSize));

    public const int MinSize = 1 << 12;

    public const int MaxSize = 1 << 20;

    /// <summary><paramref name="count"/> samples from <paramref name="start"/> on; the one after the last would be at <paramref name="stop"/>.</summary>
    public static double[] Resample(Waveform waveform, double start, double stop, int count)
    {
        double[] x = waveform.Time, y = waveform.Value;
        var result = new double[count];
        var i = Math.Clamp(FirstAfter(x, start) - 1, 0, x.Length - 2);
        var (left, right) = (Slope(x, y, i), Slope(x, y, i + 1));
        for (var k = 0; k < count; k++)
        {
            var at = start + ((stop - start) * k / count);
            var moved = false;
            while (i < x.Length - 2 && at >= x[i + 1])
            {
                i++;
                moved = true;
            }

            if (moved)
            {
                (left, right) = (Slope(x, y, i), Slope(x, y, i + 1));
            }

            var h = x[i + 1] - x[i];
            var u = Math.Clamp((at - x[i]) / h, 0, 1);
            double u2 = u * u, u3 = u2 * u;
            result[k] = (y[i] * ((2 * u3) - (3 * u2) + 1)) + (h * left * (u3 - (2 * u2) + u)) + (y[i + 1] * ((3 * u2) - (2 * u3))) + (h * right * (u3 - u2));
        }

        return result;
    }

    private static int FirstAfter(double[] x, double at)
    {
        var i = Array.BinarySearch(x, at);
        return i >= 0 ? i + 1 : ~i;
    }

    /// <summary>The slope at a point: that of its two sides, leaning to the one that continues its neighbour more smoothly.</summary>
    private static double Slope(double[] x, double[] y, int i)
    {
        double m1 = Side(x, y, i - 2), m2 = Side(x, y, i - 1), m3 = Side(x, y, i), m4 = Side(x, y, i + 1);
        var w1 = Math.Abs(m4 - m3) + (Math.Abs(m4 + m3) / 2);
        var w2 = Math.Abs(m2 - m1) + (Math.Abs(m2 + m1) / 2);
        return w1 + w2 == 0 ? 0 : ((w1 * m2) + (w2 * m3)) / (w1 + w2);
    }

    /// <summary>The slope between points i and i + 1, continued in a straight line of slopes past the ends.</summary>
    private static double Side(double[] x, double[] y, int i)
    {
        var last = x.Length - 2;
        return i < 0 ? (2 * Side(x, y, i + 1)) - Side(x, y, i + 2)
            : i > last ? (2 * Side(x, y, i - 1)) - Side(x, y, i - 2)
            : (y[i + 1] - y[i]) / (x[i + 1] - x[i]);
    }
}
