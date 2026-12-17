using System.Numerics;

namespace Melange.Results.Tests;

/// <summary>In-memory vectors that count their reads and use the interface's default bulk reads.</summary>
internal sealed class CountingStorage(Complex[] values, bool complex) : IVectorStorage
{
    public long Reads { get; private set; }

    public int Length => values.Length;

    public bool IsComplex => complex;

    public double GetReal(int index)
    {
        Reads++;
        return values[index].Real;
    }

    public Complex GetComplex(int index)
    {
        Reads++;
        return values[index];
    }
}

internal static class TestVectors
{
    public static ResultVector Real(string name, IEnumerable<double> values) =>
        new(name, VectorKind.Other, new CountingStorage([.. values.Select(v => new Complex(v, 0))], complex: false));

    public static ResultVector Complex(string name, IEnumerable<Complex> values) =>
        new(name, VectorKind.Other, new CountingStorage([.. values], complex: true));

    public static long Reads(ResultVector vector) => ((CountingStorage)vector.Storage).Reads;

    /// <summary>Strictly rising x with random spacing, like an adaptive SPICE time step.</summary>
    public static double[] RisingScale(Random random, int count)
    {
        var x = new double[count];
        for (var i = 1; i < count; i++)
        {
            x[i] = x[i - 1] + (random.NextDouble() < 0.1 ? 1e-3 : random.NextDouble());
        }

        return x;
    }
}
