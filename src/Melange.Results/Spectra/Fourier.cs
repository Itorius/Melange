using System.Numerics;

namespace Melange.Results.Spectra;

/// <summary>The discrete Fourier transform of real samples, and the windows used with it.</summary>
public static class Fourier
{
    /// <summary>
    /// The first half of the transform (bins 0 to n/2) of <paramref name="samples"/>, whose number is a power of two.
    /// Not scaled: bin 0 is the sum of the samples.
    /// </summary>
    public static Complex[] Transform(ReadOnlySpan<double> samples)
    {
        var n = samples.Length;
        if (n < 2 || !BitOperations.IsPow2(n))
        {
            throw new ArgumentException($"The number of samples must be a power of two, not {n}.", nameof(samples));
        }

        // Even samples as real parts and odd ones as imaginary parts: one complex transform of half the length.
        var half = n / 2;
        var z = new Complex[half];
        for (var i = 0; i < half; i++)
        {
            z[i] = new Complex(samples[2 * i], samples[(2 * i) + 1]);
        }

        TransformInPlace(z);
        var result = new Complex[half + 1];
        for (var k = 0; k <= half; k++)
        {
            Complex a = z[k % half], b = Complex.Conjugate(z[(half - k) % half]);
            var even = (a + b) / 2;
            var odd = (a - b) / new Complex(0, 2);
            result[k] = even + (Turn(k, n) * odd);
        }

        return result;
    }

    /// <summary>The window's weights for <paramref name="count"/> samples of a repeating stretch.</summary>
    public static double[] Weights(SpectrumWindow window, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        double[] terms = window switch
        {
            SpectrumWindow.Hann => [0.5, 0.5],
            SpectrumWindow.FlatTop => [0.21557895, 0.41663158, 0.277263158, 0.083578947, 0.006947368],
            SpectrumWindow.BlackmanHarris => [0.35875, 0.48829, 0.14128, 0.01168],
            SpectrumWindow.None => [1],
            _ => throw new ArgumentOutOfRangeException(nameof(window), window, null),
        };
        var weights = new double[count];
        for (var i = 0; i < count; i++)
        {
            var sum = 0.0;
            for (var t = 0; t < terms.Length; t++)
            {
                sum += (t % 2 == 0 ? 1 : -1) * terms[t] * Math.Cos(2 * Math.PI * t * i / count);
            }

            weights[i] = sum;
        }

        return weights;
    }

    private static Complex Turn(long k, long n)
    {
        var (sin, cos) = Math.SinCos(-2 * Math.PI * k / n);
        return new Complex(cos, sin);
    }

    private static void TransformInPlace(Complex[] z)
    {
        var n = z.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (z[i], z[j]) = (z[j], z[i]);
            }
        }

        var turns = new Complex[Math.Max(1, n / 2)];
        for (var k = 0; k < turns.Length; k++)
        {
            turns[k] = Turn(k, n);
        }

        for (var size = 2; size <= n; size *= 2)
        {
            var half = size / 2;
            var stride = n / size;
            for (var start = 0; start < n; start += size)
            {
                for (var k = 0; k < half; k++)
                {
                    var odd = turns[k * stride] * z[start + k + half];
                    var even = z[start + k];
                    z[start + k] = even + odd;
                    z[start + k + half] = even - odd;
                }
            }
        }
    }
}
