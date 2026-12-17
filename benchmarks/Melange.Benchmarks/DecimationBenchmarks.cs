using BenchmarkDotNet.Attributes;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.LTspice;

namespace Melange.Benchmarks;

[MemoryDiagnoser]
public class DecimationBenchmarks
{
    private const int Columns = 2000;

    private Dataset _data = null!;
    private TraceSamples _samples = null!;
    private MinMaxPyramid _pyramid = null!;
    private double[] _full = null!;
    private double[] _zoomed = null!;
    private readonly TracePoints _output = new();

    [Params(1_000_000, 10_000_000)]
    public int Points { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = LargeFile.Open(Points);
        var plot = _data.Plots[0];
        _samples = new TraceSamples(plot.Scale!, plot.Find("V(out)")!);
        _pyramid = MinMaxPyramid.Build(_samples);
        var end = plot.Scale![Points - 1];
        _full = Edges(0, end);
        _zoomed = Edges(end * 0.4, end * 0.41);
    }

    [GlobalCleanup]
    public void Cleanup() => _data.Dispose();

    [Benchmark]
    public Dataset OpenHeader()
    {
        using var data = LTspiceRawReader.Open(LargeFile.Path(Points));
        return data;
    }

    [Benchmark]
    public MinMaxPyramid BuildPyramid() => MinMaxPyramid.Build(_samples);

    [Benchmark]
    public int DecimateWholeTrace()
    {
        Decimator.Decimate(_pyramid, 0, Points, _full, _output);
        return _output.Count;
    }

    [Benchmark]
    public int DecimateOnePercent()
    {
        Decimator.Decimate(_pyramid, 0, Points, _zoomed, _output);
        return _output.Count;
    }

    private static double[] Edges(double from, double to) =>
        [.. Enumerable.Range(0, Columns + 1).Select(k => from + ((to - from) * k / Columns))];
}
