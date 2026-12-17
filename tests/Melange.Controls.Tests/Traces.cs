using System.Numerics;
using Avalonia.Media;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.Controls.Tests;

/// <summary>In-memory vectors that count their reads.</summary>
internal sealed class CountingStorage(double[] values) : IVectorStorage
{
    public long Reads { get; private set; }

    public int Length => values.Length;

    public bool IsComplex => false;

    public double GetReal(int index)
    {
        Reads++;
        return values[index];
    }

    public Complex GetComplex(int index) => new(GetReal(index), 0);
}

internal static class Traces
{
    public static PlotTrace Make(double[] x, double[] y, Color? color = null)
    {
        var source = new TraceSamples(
            new ResultVector("time", VectorKind.Time, new CountingStorage(x)),
            new ResultVector("V(out)", VectorKind.Voltage, new CountingStorage(y)));
        return new PlotTrace("V(out)", color ?? Colors.Red, MinMaxPyramid.Build(source, TestContext.Current.CancellationToken));
    }

    public static long Reads(PlotTrace trace) =>
        ((CountingStorage)trace.Source.Scale.Storage).Reads + ((CountingStorage)trace.Source.Vector.Storage).Reads;
}
