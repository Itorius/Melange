using System.Numerics;
using Melange.Core.Diagnostics;
using Melange.Results.Digital;

namespace Melange.Results.Expressions;

/// <summary>
/// An expression of result vectors, such as <c>V(out)/V(in)</c> or <c>d(V(a,b))*10u</c>
/// (docs/architecture/06-results.md, "Expressions"). The syntax follows LTspice's waveform arithmetic. Its
/// <see cref="Vector"/> evaluates points when they are read, so it plots, decimates and measures like any other.
/// </summary>
public sealed class TraceExpression
{
    private TraceExpression(string text, ResultVector vector, IReadOnlyList<ResultVector> references)
    {
        Text = text;
        Vector = vector;
        References = references;
    }

    /// <summary>The expression as written, without spaces around it.</summary>
    public string Text { get; }

    /// <summary>The values, named after <see cref="Text"/>.</summary>
    public ResultVector Vector { get; }

    /// <summary>The result vectors it uses, each once.</summary>
    public IReadOnlyList<ResultVector> References { get; }

    /// <summary>The functions expressions can use, by name.</summary>
    public static IReadOnlyCollection<string> Functions => ExpressionParser.FunctionNames;

    /// <summary>
    /// Parses <paramref name="text"/> against the vectors of <paramref name="plot"/>. On failure
    /// <paramref name="problem"/> is an error whose location points into the text.
    /// </summary>
    /// <param name="text">The expression.</param>
    /// <param name="plot">The results it is about.</param>
    /// <param name="expression">The expression, or null on failure.</param>
    /// <param name="problem">What is wrong, or null on success.</param>
    /// <param name="find">Finds a vector by a name as the user writes it; the plot's own names when null.</param>
    /// <param name="vectorName">The name of the vector; the text when null.</param>
    public static bool TryParse(string? text, Plot plot, out TraceExpression? expression, out Diagnostic? problem, Func<string, ResultVector?>? find = null, string? vectorName = null)
    {
        ArgumentNullException.ThrowIfNull(plot);
        expression = null;
        var parser = new ExpressionParser(text ?? "", plot, find ?? plot.Find);
        ExpressionNode node;
        try
        {
            node = parser.Parse();
        }
        catch (ExpressionException e)
        {
            problem = e.Problem;
            return false;
        }

        problem = null;
        var name = text!.Trim();
        var unit = node.Unit.Symbol;
        var kind = unit switch
        {
            "V" => VectorKind.Voltage,
            "A" => VectorKind.Current,
            _ => node.Logic is null ? VectorKind.Other : VectorKind.Digital,
        };
        expression = new TraceExpression(name, new ResultVector(vectorName ?? name, kind, new Storage(node, plot.PointCount), unit), parser.References);
        return true;
    }

    private sealed class Storage(ExpressionNode node, int length) : ILogicStorage
    {
        public LogicLane? Logic => node.Logic;

        public int Length => length;

        public bool IsComplex => node.IsComplex;

        public double GetReal(int index)
        {
            Span<double> one = stackalloc double[1];
            ReadReal(index, one);
            return one[0];
        }

        public Complex GetComplex(int index)
        {
            Span<Complex> one = stackalloc Complex[1];
            ReadComplex(index, one);
            return one[0];
        }

        public void ReadReal(int start, Span<double> destination)
        {
            Check(start, destination.Length);
            node.Read(start, destination);

            // A gap in the plot, as for derived quantities such as dB.
            for (var i = 0; i < destination.Length; i++)
            {
                if (!double.IsFinite(destination[i]))
                {
                    destination[i] = double.NaN;
                }
            }
        }

        public void ReadComplex(int start, Span<Complex> destination)
        {
            Check(start, destination.Length);
            node.Read(start, destination);
        }

        private void Check(int start, int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(start, length - count);
        }
    }
}
