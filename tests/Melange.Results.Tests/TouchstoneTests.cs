using System.Numerics;
using System.Text;

namespace Melange.Results.Tests;

public class TouchstoneTests
{
    /// <summary>S-parameters whose real part is the two port numbers, such as 21, and whose imaginary part is the point.</summary>
    private static Dataset Numbered(int ports, int points, params double[] impedances) =>
        Of(ports, points, (to, from, point) => new Complex((to * 10) + from, point), impedances);

    private static Dataset Of(int ports, int points, Func<int, int, int, Complex> value, params double[] impedances)
    {
        var numbers = Enumerable.Range(1, ports).ToList();
        var vectors = numbers.SelectMany(to => numbers.Select(from => new ResultVector(SParameterVectors.Name('S', to, from), VectorKind.Other, new Values([.. Enumerable.Range(0, points).Select(p => value(to, from, p))]))));
        var scale = new ResultVector("frequency", VectorKind.Frequency, new Values([.. Enumerable.Range(1, points).Select(p => new Complex(p * 1e6, 0))]));
        var plot = new Plot("SP Analysis", AnalysisKind.SParameters, scale, [.. vectors], [new StepRange(0, 0, points, new Dictionary<string, double>())], isComplex: true);
        return new Dataset("", "", [plot]) { PortImpedances = impedances };
    }

    private static string[] Write(Dataset dataset, int step = 0, params string[] comments)
    {
        using var output = new MemoryStream();
        Touchstone.Write(output, dataset, step, comments);
        return Encoding.UTF8.GetString(output.ToArray()).TrimEnd('\n').Split('\n');
    }

    [Fact]
    public void One_port_is_a_line_for_each_frequency() =>
        Assert.Equal(["! Antenna at 20 ?C", "# HZ S RI R 75", "1000000 11 0", "2000000 11 1"], Write(Numbered(1, 2, 75), 0, "Antenna\nat 20 °C"));

    [Fact]
    public void Two_ports_have_S21_before_S12() =>
        Assert.Equal(["# HZ S RI R 50", "1000000 11 0 21 0 12 0 22 0"], Write(Numbered(2, 1, 50, 50)));

    [Fact]
    public void More_ports_have_a_line_for_each_row_with_four_at_most()
    {
        Assert.Equal(["# HZ S RI R 50", "1000000 11 0 12 0 13 0", " 21 0 22 0 23 0", " 31 0 32 0 33 0"], Write(Numbered(3, 1)));
        Assert.Equal(["1000000 11 0 12 0 13 0 14 0", " 15 0", " 21 0 22 0 23 0 24 0", " 25 0"], Write(Numbered(5, 1))[1..5]);
    }

    [Fact]
    public void Ports_with_different_impedances_are_converted_to_that_of_port_1()
    {
        // A series resistance between two ports: S from its definition, with the impedances of the ports.
        static Complex[,] Series(double r, double z1, double z2)
        {
            var sum = r + z1 + z2;
            return new Complex[,] { { (r + z2 - z1) / sum, 2 * Math.Sqrt(z1 * z2) / sum }, { 2 * Math.Sqrt(z1 * z2) / sum, (r + z1 - z2) / sum } };
        }

        var mixed = Series(30, 50, 75);
        var expected = Series(30, 50, 50);

        var converted = Touchstone.Renormalise(mixed, [50, 75], 50);
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal(expected[i / 2, i % 2].Real, converted[i / 2, i % 2].Real, 12));
        var lines = Write(Of(2, 1, (to, from, _) => mixed[to - 1, from - 1], 50, 75));
        Assert.Equal(["! Converted to 50 ohm; the ports have 50, 75 ohm", "# HZ S RI R 50", "1000000 0.2307692308 0 0.7692307692 0 0.7692307692 0 0.2307692308 0"], lines);

        // A direct connection has no Y or Z matrix.
        var through = Touchstone.Renormalise(Series(0, 50, 75), [50, 75], 50);
        Assert.Equal([0, 1, 1, 0], new[] { through[0, 0], through[0, 1], through[1, 0], through[1, 1] }.Select(s => Math.Round(s.Real, 12)));
    }

    [Fact]
    public void Each_step_of_an_ngspice_result_is_a_file_with_the_noise_of_the_circuit()
    {
        using var data = Ngspice.NgspiceRawReader.Open(Fixtures.Ngspice("s-parameters.raw"));

        Assert.Equal([2, 2], data.Plots.Select(p => p.Steps.Count));
        var pad = Write(data);
        Assert.Equal(8, pad.Length);
        var s = pad[1].Split(' ').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal([1e6, 0, 0, 0.708, 0, 0.708, 0, 0, 0], s.Select(v => Math.Round(v, 3)));
        Assert.StartsWith("1000000 3.0000", pad[5], StringComparison.Ordinal);
        Assert.NotEqual(pad[1], Write(data, 1)[1]);
    }

    [Fact]
    public void Other_results_have_nothing_to_write()
    {
        using var data = Ngspice.NgspiceRawReader.Open(Fixtures.Ngspice("ac.raw"));
        Assert.Null(Touchstone.PlotOf(data));
        Assert.Throws<InvalidOperationException>(() => Write(data));
    }

    private sealed class Values(Complex[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => true;

        public double GetReal(int index) => values[index].Real;

        public Complex GetComplex(int index) => values[index];
    }
}
