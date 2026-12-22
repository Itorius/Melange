using System.Numerics;
using Melange.Results.Decimation;
using Melange.Results.Expressions;
using Melange.Results.LTspice;

namespace Melange.Results.Tests;

public sealed class ExpressionTests
{
    private static ResultVector Of(string name, VectorKind kind, double[] values) => new(name, kind, new CountingStorage([.. values.Select(v => new Complex(v, 0))], false));

    /// <summary>Two steps of a transient: y = t² and a current, on uneven times.</summary>
    private static Plot Stepped()
    {
        double[] t = [0, 1, 3, 4, 0, 2, 3, 7];
        return new Plot("tran", AnalysisKind.Transient, Of("time", VectorKind.Time, t),
        [
            Of("V(a)", VectorKind.Voltage, [.. t.Select(x => x * x)]),
            Of("V(b)", VectorKind.Voltage, [.. t.Select(x => 1 + x)]),
            Of("V(in+)", VectorKind.Voltage, [.. t.Select(_ => 5.0)]),
            Of("I(R1)", VectorKind.Current, [.. t.Select(x => 2 * x)]),
        ], [new StepRange(0, 0, 4, new Dictionary<string, double>()), new StepRange(1, 4, 4, new Dictionary<string, double>())], false);
    }

    private static Plot Ac()
    {
        double[] f = [1, 10, 100, 1000];
        Complex H(double x) => 1 / new Complex(1, x / 100);
        return new Plot("ac", AnalysisKind.Ac, new ResultVector("frequency", VectorKind.Frequency, new CountingStorage([.. f.Select(x => new Complex(x, 0))], true)),
        [
            new ResultVector("V(out)", VectorKind.Voltage, new CountingStorage([.. f.Select(x => 2 * H(x))], true)),
            new ResultVector("V(in)", VectorKind.Voltage, new CountingStorage([.. f.Select(_ => new Complex(2, 0))], true)),
        ], [new StepRange(0, 0, 4, new Dictionary<string, double>())], true);
    }

    private static ResultVector Parse(string text, Plot? plot = null)
    {
        Assert.True(TraceExpression.TryParse(text, plot ?? Stepped(), out var expression, out var problem), problem?.Message);
        return expression!.Vector;
    }

    [Theory]
    [InlineData("1+2*3", 7)]
    [InlineData("(1+2)*3", 9)]
    [InlineData("-2^2", -4)]
    [InlineData("2^-1", 0.5)]
    [InlineData("2^3^2", 512)]
    [InlineData("2**3*2", 16)]
    [InlineData("8/4/2", 1)]
    [InlineData("5 - 3 - 1", 1)]
    [InlineData("4k7", 4700)]
    [InlineData("1m*1Meg", 1000)]
    [InlineData("2e-3*1e+3", 2)]
    [InlineData("2e3-1", 1999)]
    [InlineData("sqrt(16)+abs(-3)", 7)]
    [InlineData("cos(pi)", -1)]
    [InlineData("ln(e)+log(e)+log10(100)", 4)]
    [InlineData("max(2,min(9,5))", 5)]
    [InlineData("db(10)", 20)]
    [InlineData("--1", 1)]
    [InlineData("im(i*i+3*i)", 3)]
    public void Arithmetic(string text, double expected) => Assert.Equal(expected, Parse(text)[0], 9);

    [Fact]
    public void Vectors_combine_point_by_point()
    {
        Assert.Equal([-1, -1, 5, 11, -1, 1, 5, 41], Parse("V(a)-V(b)").ToArray());
        Assert.Equal([-1, -1, 5, 11, -1, 1, 5, 41], Parse("v( a , B )").ToArray());
        Assert.Equal([0, 1, 9], Parse("V(a,0)").ToArray(0, 3));
        Assert.Equal([5, 7], Parse("V(in+)+I(R1)").ToArray(0, 2));
        Assert.Equal([0, 2, 6], Parse("time*2").ToArray(0, 3));
        Assert.Equal([0, 2, 6], Parse("\"I(R1)\"").ToArray(0, 3));
    }

    [Theory]
    [InlineData("V(a)*I(R1)", "W")]
    [InlineData("V(a)/I(R1)", "Ω")]
    [InlineData("I(R1)/V(a)", "S")]
    [InlineData("V(a)*2+1", "V")]
    [InlineData("V(a)/V(b)", "")]
    [InlineData("V(a)+I(R1)", "")]
    [InlineData("db(V(a))", "dB")]
    [InlineData("sqrt(V(a)^2+V(b)^2)", "V")]
    [InlineData("d(V(a))", "V/s")]
    [InlineData("integ(V(a)*I(R1))", "J")]
    [InlineData("1/time", "Hz")]
    [InlineData("exp(V(a))", "")]
    public void Units_follow_the_operands(string text, string unit) => Assert.Equal(unit, Parse(text).Unit);

    [Fact]
    public void Derivative_and_integral_stay_inside_each_step()
    {
        // t² on uneven times: exact inside a step, one-sided at its ends.
        Assert.Equal([1, 2, 6, 7, 2, 4, 6, 10], Parse("d(V(a))").ToArray());

        // The integral of 2t is t², exactly, for the trapezoidal rule.
        Assert.Equal([0, 1, 9, 16, 0, 4, 9, 49], Parse("integ(I(R1))").ToArray());

        // Any range reads the same as the whole.
        foreach (var text in new[] { "d(V(a))", "integ(I(R1))", "integ(d(V(a)))" })
        {
            var all = Parse(text).ToArray();
            for (var start = 0; start < 8; start++)
            {
                for (var count = 0; count <= 8 - start; count++)
                {
                    Assert.Equal(all[start..(start + count)], Parse(text).ToArray(start, count));
                }
            }
        }
    }

    [Fact]
    public void A_long_integral_reads_the_same_from_anywhere()
    {
        var random = new Random(7);
        var x = TestVectors.RisingScale(random, 200_000);
        var y = x.Select(_ => random.NextDouble() - 0.4).ToArray();
        var plot = new Plot("t", AnalysisKind.Transient, Of("time", VectorKind.Time, x), [Of("V(a)", VectorKind.Voltage, y)], [new StepRange(0, 0, x.Length, new Dictionary<string, double>())], false);
        var expected = new double[x.Length];
        for (var i = 1; i < x.Length; i++)
        {
            expected[i] = expected[i - 1] + ((y[i] + y[i - 1]) / 2 * (x[i] - x[i - 1]));
        }

        var vector = Parse("integ(V(a))", plot);
        foreach (var i in new[] { 0, 255, 256, 257, 65_535, 65_536, 65_537, 131_072, 199_999 })
        {
            Assert.Equal(expected[i], vector[i], 6);
        }

        var middle = vector.ToArray(65_000, 1_000);
        Assert.Equal(expected[65_999], middle[999], 6);
    }

    [Fact]
    public void Ac_results_stay_complex_until_a_function_makes_them_real()
    {
        var gain = Parse("V(out)/V(in)", Ac());
        Assert.True(gain.IsComplex);
        Assert.Equal(1 / Math.Sqrt(2), gain.GetComplex(2).Magnitude, 9);
        Assert.Equal(-45, TraceSamples.Derive(gain.GetComplex(2), TraceQuantity.PhaseDegrees), 9);

        var db = Parse("db(V(out)/V(in))", Ac());
        Assert.False(db.IsComplex);
        Assert.Equal(-3.0103, db[2], 4);
        Assert.Equal(-45, Parse("ph(V(out)/V(in))", Ac())[2], 9);
        Assert.Equal(100, Parse("freq", Ac())[2]);
        Assert.False(Parse("freq", Ac()).IsComplex);
        Assert.Equal(200 * Math.PI, Parse("w", Ac())[2], 9);
        Assert.Equal(1, Parse("mag(1+i*freq/100)*mag(V(out)/V(in))", Ac())[3], 9);
    }

    [Theory]
    [InlineData("", ExpressionCodes.Empty, 1)]
    [InlineData("  ", ExpressionCodes.Empty, 1)]
    [InlineData("V(a)+", ExpressionCodes.Syntax, 6)]
    [InlineData("V(a", ExpressionCodes.Syntax, 2)]
    [InlineData("(1+2", ExpressionCodes.Syntax, 1)]
    [InlineData("1+2)", ExpressionCodes.Syntax, 4)]
    [InlineData("1 2", ExpressionCodes.Syntax, 3)]
    [InlineData("2*%", ExpressionCodes.Syntax, 3)]
    [InlineData("1+V(nope)", ExpressionCodes.UnknownVector, 3)]
    [InlineData("1+foo", ExpressionCodes.UnknownName, 3)]
    [InlineData("freq", ExpressionCodes.UnknownName, 1)]
    [InlineData("sqrt", ExpressionCodes.Arguments, 1)]
    [InlineData("sqrt(1,2)", ExpressionCodes.Arguments, 1)]
    [InlineData("max(1)", ExpressionCodes.Arguments, 1)]
    public void Problems_say_where_they_are(string text, string code, int column)
    {
        Assert.False(TraceExpression.TryParse(text, Stepped(), out var expression, out var problem));
        Assert.Null(expression);
        Assert.Equal(code, problem!.Code);
        Assert.Equal(column, problem.Location!.Value.Column);
    }

    [Fact]
    public void Functions_of_real_values_refuse_ac_results()
    {
        Assert.False(TraceExpression.TryParse("max(V(out),1)", Ac(), out _, out var problem));
        Assert.Equal(ExpressionCodes.NeedsReal, problem!.Code);
    }

    [Fact]
    public void Deep_nesting_is_refused_rather_than_crashing()
    {
        foreach (var text in new[] { new string('(', 100_000), string.Concat(Enumerable.Repeat("2^", 100_000)) + "1", string.Concat(Enumerable.Repeat("sqrt(", 100_000)) })
        {
            Assert.False(TraceExpression.TryParse(text, Stepped(), out _, out var problem));
            Assert.Equal(ExpressionCodes.Syntax, problem!.Code);
        }
    }

    [Fact]
    public void Values_that_are_not_finite_are_gaps()
    {
        Assert.True(double.IsNaN(Parse("1/V(a)")[0]));
        Assert.True(double.IsNaN(Parse("ln(V(a))")[0]));
        Assert.True(double.IsNaN(Parse("sqrt(-1)")[0]));
    }

    [Fact]
    public void Parsing_reads_no_data_and_lists_what_is_used()
    {
        var plot = Stepped();
        Assert.True(TraceExpression.TryParse(" V(a)*V(a)-V(b) ", plot, out var expression, out _));
        Assert.Equal("V(a)*V(a)-V(b)", expression!.Text);
        Assert.Equal(["V(a)", "V(b)"], expression.References.Select(r => r.Name));
        Assert.All(plot.Vectors, v => Assert.Equal(0, TestVectors.Reads(v)));
    }

    [Fact]
    public void Names_can_be_the_users_own()
    {
        var plot = Stepped();
        Assert.True(TraceExpression.TryParse("V(Vin-)*2", plot, out var expression, out _, name => name == "V(Vin-)" ? plot.Find("V(a)") : null));
        Assert.Equal(18, expression!.Vector[2]);
    }

    [Fact]
    public void Expressions_of_a_file_decimate_like_vectors()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var plot = data.Plots[0];
        var vector = Parse("V(in)-V(out)", plot);
        var pyramid = MinMaxPyramid.Build(new TraceSamples(plot.Scale!, vector), TestContext.Current.CancellationToken);
        var expected = plot.Find("V(in)")!.ToArray().Zip(plot.Find("V(out)")!.ToArray(), (a, b) => a - b).ToArray();
        Assert.Equal(expected, vector.ToArray());
        Assert.Equal(expected.Min(), pyramid.Query(0, vector.Length).Min);
        Assert.Equal(expected.Max(), pyramid.Query(0, vector.Length).Max);
    }
}
