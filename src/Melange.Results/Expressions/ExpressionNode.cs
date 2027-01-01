using System.Buffers;
using System.Numerics;
using Melange.Results.Digital;

namespace Melange.Results.Expressions;

/// <summary>
/// A node of a parsed expression, which evaluates any range of points on demand. Nodes keep no state that
/// depends on the caller, so several threads can read at once.
/// </summary>
internal abstract class ExpressionNode(bool isComplex, ExpressionUnit unit)
{
    public bool IsComplex { get; } = isComplex;

    public ExpressionUnit Unit { get; } = unit;

    /// <summary>The digital signals this is; null for other values.</summary>
    public virtual LogicLane? Logic => null;

    /// <summary>The value when it is the same at every point, else null.</summary>
    public virtual double? Constant => null;

    /// <summary>Evaluates the real parts of <c>destination.Length</c> points from <paramref name="start"/>.</summary>
    public virtual void Read(int start, Span<double> destination)
    {
        using var values = new Rented<Complex>(destination.Length);
        Read(start, values.Span);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = values.Span[i].Real;
        }
    }

    public virtual void Read(int start, Span<Complex> destination)
    {
        using var values = new Rented<double>(destination.Length);
        Read(start, values.Span);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = values.Span[i];
        }
    }
}

/// <summary>A pooled buffer, returned when disposed.</summary>
internal readonly struct Rented<T>(int length) : IDisposable
{
    private readonly T[] _array = ArrayPool<T>.Shared.Rent(length);

    public Span<T> Span => _array.AsSpan(0, length);

    public void Dispose() => ArrayPool<T>.Shared.Return(_array);
}

internal sealed class NumberNode(Complex value) : ExpressionNode(value.Imaginary != 0, ExpressionUnit.Number)
{
    public override double? Constant => IsComplex ? null : value.Real;

    public override void Read(int start, Span<double> destination) => destination.Fill(value.Real);

    public override void Read(int start, Span<Complex> destination) => destination.Fill(value);
}

/// <summary>A vector of the results. The scale is read as real: AC results store the frequency as a complex number.</summary>
internal sealed class VectorNode(ResultVector vector, bool isScale) : ExpressionNode(vector.IsComplex && !isScale, ExpressionUnit.Of(vector))
{
    public ResultVector Vector => vector;

    public override LogicLane? Logic => LogicLane.Of(vector);

    public override void Read(int start, Span<double> destination) => vector.ReadReal(start, destination);

    public override void Read(int start, Span<Complex> destination)
    {
        if (IsComplex)
        {
            vector.ReadComplex(start, destination);
        }
        else
        {
            base.Read(start, destination);
        }
    }
}

internal sealed class UnaryNode(ExpressionNode operand, bool isComplex, ExpressionUnit unit, Func<double, double>? real, Func<Complex, Complex>? complex) : ExpressionNode(isComplex, unit)
{
    public override double? Constant => operand.Constant is { } value && real is not null ? real(value) : null;

    public override void Read(int start, Span<double> destination)
    {
        if (operand.IsComplex)
        {
            using var values = new Rented<Complex>(destination.Length);
            operand.Read(start, values.Span);
            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = complex!(values.Span[i]).Real;
            }

            return;
        }

        operand.Read(start, destination);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = real!(destination[i]);
        }
    }

    public override void Read(int start, Span<Complex> destination)
    {
        if (!IsComplex)
        {
            base.Read(start, destination);
            return;
        }

        operand.Read(start, destination);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = complex!(destination[i]);
        }
    }
}

internal sealed class BinaryNode(ExpressionNode left, ExpressionNode right, ExpressionUnit unit, Func<double, double, double> real, Func<Complex, Complex, Complex>? complex)
    : ExpressionNode(left.IsComplex || right.IsComplex, unit)
{
    public override double? Constant => left.Constant is { } a && right.Constant is { } b ? real(a, b) : null;

    public override void Read(int start, Span<double> destination)
    {
        if (IsComplex)
        {
            base.Read(start, destination);
            return;
        }

        using var other = new Rented<double>(destination.Length);
        left.Read(start, destination);
        right.Read(start, other.Span);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = real(destination[i], other.Span[i]);
        }
    }

    public override void Read(int start, Span<Complex> destination)
    {
        if (!IsComplex)
        {
            base.Read(start, destination);
            return;
        }

        using var other = new Rented<Complex>(destination.Length);
        left.Read(start, destination);
        right.Read(start, other.Span);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = complex!(destination[i], other.Span[i]);
        }
    }
}

/// <summary>What <c>d()</c> and <c>integ()</c> need of a plot: its scale, and where each step starts and ends.</summary>
internal sealed class ScaleSteps(ResultVector scale, IReadOnlyList<StepRange> steps)
{
    private readonly int[] _starts = [.. steps.Where(s => s.Count > 0).Select(s => s.Start).Order()];

    public ResultVector Scale { get; } = scale;

    /// <summary>The points <c>[Start, End)</c> of the step that holds <paramref name="index"/>.</summary>
    public (int Start, int End) StepOf(int index)
    {
        var found = Array.BinarySearch(_starts, index);
        var i = found >= 0 ? found : ~found - 1;
        return (i < 0 ? 0 : _starts[i], i + 1 < _starts.Length ? _starts[i + 1] : Scale.Length);
    }
}

/// <summary>
/// The derivative with respect to the scale. Inside a step it weighs the slopes before and after a point by the
/// opposite interval (exact for a parabola on uneven time steps); at a step's ends it is the slope of the one side.
/// </summary>
internal sealed class DerivativeNode(ExpressionNode operand, ScaleSteps steps)
    : ExpressionNode(operand.IsComplex, ExpressionUnit.Quotient(operand.Unit, ExpressionUnit.Of(steps.Scale)))
{
    public override void Read(int start, Span<Complex> destination)
    {
        if (destination.IsEmpty)
        {
            return;
        }

        // One neighbour on each side.
        var lo = Math.Max(0, start - 1);
        var hi = Math.Min(steps.Scale.Length, start + destination.Length + 1);
        using var xs = new Rented<double>(hi - lo);
        using var ys = new Rented<Complex>(hi - lo);
        steps.Scale.ReadReal(lo, xs.Span);
        operand.Read(lo, ys.Span);

        var (stepStart, stepEnd) = steps.StepOf(start);
        for (var i = 0; i < destination.Length; i++)
        {
            var at = start + i;
            if (at >= stepEnd)
            {
                (stepStart, stepEnd) = steps.StepOf(at);
            }

            var k = at - lo;
            double before = at > stepStart ? xs.Span[k] - xs.Span[k - 1] : 0, after = at + 1 < stepEnd ? xs.Span[k + 1] - xs.Span[k] : 0;
            destination[i] = (before, after) switch
            {
                (0, 0) => new Complex(double.NaN, 0),
                (0, _) => (ys.Span[k + 1] - ys.Span[k]) / after,
                (_, 0) => (ys.Span[k] - ys.Span[k - 1]) / before,
                _ => (((ys.Span[k] - ys.Span[k - 1]) / before * after) + ((ys.Span[k + 1] - ys.Span[k]) / after * before)) / (before + after),
            };
        }
    }
}

/// <summary>
/// The running integral over the scale (trapezoidal), from 0 at the start of each step. The first read goes through
/// all points once and keeps the sum at every <see cref="Block"/>th point; later reads start from there.
/// </summary>
internal sealed class IntegralNode : ExpressionNode
{
    private const int Block = 256;
    private const int Chunk = Block * 256;

    private readonly ExpressionNode _operand;
    private readonly ScaleSteps _steps;

    // Not cached when it throws (the file was unreadable then), so a later read tries again.
    private readonly Lazy<Complex[]> _sums;

    public IntegralNode(ExpressionNode operand, ScaleSteps steps)
        : base(operand.IsComplex, ExpressionUnit.Product(operand.Unit, ExpressionUnit.Of(steps.Scale)))
    {
        _operand = operand;
        _steps = steps;
        _sums = new Lazy<Complex[]>(Sum, LazyThreadSafetyMode.PublicationOnly);
    }

    public override void Read(int start, Span<Complex> destination)
    {
        if (destination.IsEmpty)
        {
            return;
        }

        var sums = _sums.Value;
        var block = start / Block;
        var from = block * Block;
        using var values = new Rented<Complex>(start + destination.Length - from);
        Accumulate(from, sums[block], values.Span);
        values.Span[(start - from)..].CopyTo(destination);
    }

    private Complex[] Sum()
    {
        var length = _steps.Scale.Length;
        var sums = new Complex[(length + Block - 1) / Block];
        using var values = new Rented<Complex>(Math.Min(Chunk, Math.Max(length, 1)));
        for (var start = 0; start < length; start += Chunk)
        {
            var part = values.Span[..Math.Min(Chunk, length - start)];
            var first = start == 0 ? Complex.Zero : Next(start, values.Span[^1]);
            Accumulate(start, first, part);
            for (var i = 0; i < part.Length; i += Block)
            {
                sums[(start + i) / Block] = part[i];
            }
        }

        return sums;
    }

    /// <summary>The integral at <paramref name="index"/>, given the one at the point before.</summary>
    private Complex Next(int index, Complex previous)
    {
        if (_steps.StepOf(index).Start == index)
        {
            return Complex.Zero;
        }

        Span<double> x = stackalloc double[2];
        Span<Complex> y = stackalloc Complex[2];
        _steps.Scale.ReadReal(index - 1, x);
        _operand.Read(index - 1, y);
        return previous + ((y[0] + y[1]) * ((x[1] - x[0]) / 2));
    }

    /// <summary>The integral at the points from <paramref name="start"/>, given its value at the first of them.</summary>
    private void Accumulate(int start, Complex first, Span<Complex> destination)
    {
        using var xs = new Rented<double>(destination.Length);
        _steps.Scale.ReadReal(start, xs.Span);
        _operand.Read(start, destination);

        var stepEnd = _steps.StepOf(start).End;
        var previous = destination[0];
        destination[0] = first;
        for (var i = 1; i < destination.Length; i++)
        {
            var value = destination[i];
            if (start + i >= stepEnd)
            {
                stepEnd = _steps.StepOf(start + i).End;
                destination[i] = Complex.Zero;
            }
            else
            {
                destination[i] = destination[i - 1] + ((previous + value) * ((xs.Span[i] - xs.Span[i - 1]) / 2));
            }

            previous = value;
        }
    }
}
