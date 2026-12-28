using System.Numerics;
using System.Text;

namespace Melange.Results.Tests;

public class CsvExportTests
{
    private static readonly StepRange[] One = [new(0, 0, 3, new Dictionary<string, double>())];

    private static readonly ResultVector Time = new("time", VectorKind.Time, new Values([0, 1e-6, 2.5e-3]));

    [Fact]
    public void Curves_have_a_header_with_units_and_a_row_per_sample()
    {
        // Simulators store single precision: 0.1f must not come out as 0.10000000149.
        var output = new ResultVector("V(n001)", VectorKind.Voltage, new Values([0, 0.1f, double.NaN]));
        var gain = new ResultVector("x", VectorKind.Other, new Values([1, 1 / 3.0, -2]), "V/√Hz");

        Assert.Equal(
            "time (s),V(out) (V),\"say \"\"a, b\"\" (V/sqrt(Hz))\"\r\n" +
            "0,0,1\r\n" +
            "1E-06,0.1,0.3333333333333333\r\n" +
            "0.0025,,-2\r\n",
            Curves([new("V(out)", output), new("say \"a, b\"", gain)], One));
    }

    [Fact]
    public void Complex_curves_become_decibels_and_degrees()
    {
        var output = new ResultVector("V(out)", VectorKind.Voltage, new Values([1, new Complex(0, 10), -1]));
        var turned = new ResultVector("phase", VectorKind.Other, new Values([0, 90, -180]));

        Assert.Equal("time (s),V(out) (dB),V(out) phase (deg)\r\n0,0,0\r\n1E-06,20,90\r\n0.0025,0,180\r\n", Curves([new("V(out)", output)], One));
        Assert.EndsWith("0.0025,0,-180\r\n", Curves([new("V(out)", output, turned)], One), StringComparison.Ordinal);
    }

    [Fact]
    public void Runs_go_below_each_other_with_their_parameters()
    {
        var output = new ResultVector("V(out)", VectorKind.Voltage, new Values([1, 2, 3]));
        StepRange[] runs = [new(0, 0, 1, new Dictionary<string, double> { ["R"] = 1000 }), new(2, 1, 2, new Dictionary<string, double> { ["R"] = 4700 })];

        Assert.Equal("R,time (s),V(out) (V)\r\n1000,0,1\r\n4700,1E-06,2\r\n4700,0.0025,3\r\n", Curves([new("V(out)", output)], runs));
        Assert.StartsWith("load,time (s)", Curves([new("V(out)", output)], runs, new Dictionary<string, string> { ["R"] = "load" }), StringComparison.Ordinal);

        // Runs whose values are not known are numbered from 1.
        var nameless = runs.Select(r => r with { Parameters = new Dictionary<string, double>() }).ToArray();
        Assert.StartsWith("step,time (s),V(out) (V)\r\n1,0,1\r\n3,1E-06,2\r\n", Curves([new("V(out)", output)], nameless), StringComparison.Ordinal);
    }

    [Fact]
    public void Values_are_a_table_and_only_names_beyond_ASCII_need_a_byte_order_mark()
    {
        var value = new ResultVector("x", VectorKind.Current, new Values([-1.5e-3]));
        using var plain = new MemoryStream();
        CsvExport.WriteValues(plain, [new("I(R1)", value)]);
        Assert.Equal("name,value,unit\r\nI(R1),-0.0015,A\r\n", Encoding.UTF8.GetString(plain.ToArray()));

        using var marked = new MemoryStream();
        CsvExport.WriteValues(marked, [new("I(Rµ)", value)]);
        Assert.Equal([0xEF, 0xBB, 0xBF], marked.ToArray()[..3]);
    }

    private static string Curves(IReadOnlyList<CsvCurve> curves, IReadOnlyList<StepRange> runs, IReadOnlyDictionary<string, string>? names = null)
    {
        using var stream = new MemoryStream();
        CsvExport.WriteCurves(stream, Time, curves, runs, names, TestContext.Current.CancellationToken);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class Values(Complex[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => values.Any(v => v.Imaginary != 0);

        public double GetReal(int index) => values[index].Real;

        public Complex GetComplex(int index) => values[index];
    }
}
