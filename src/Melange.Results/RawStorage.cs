using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Melange.Results;

/// <summary>What the readers of raw files share.</summary>
internal static class RawStorage
{
    public static int SizeOf(RawElement type) => type switch
    {
        RawElement.Single => 4,
        RawElement.Double => 8,
        _ => 16,
    };
}

/// <summary>How one value is stored in a binary raw file.</summary>
internal enum RawElement
{
    Single,
    Double,
    Complex,
}

/// <summary>
/// One column of a memory-mapped binary file: value i is at <c>first + i * stride</c>. Bulk reads
/// go through the mapped pointer, which is much faster than the accessor's per-value reads.
/// </summary>
internal sealed class MappedStorage(MemoryMappedViewAccessor? accessor, int length, RawElement element, long first, long stride, long[] reads, bool absolute) : IVectorStorage
{
    public int Length => length;

    public bool IsComplex => element == RawElement.Complex;

    public double GetReal(int index) => GetComplex(index).Real;

    public Complex GetComplex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, length);
        Interlocked.Increment(ref reads[0]);
        var at = first + (index * stride);
        var value = element switch
        {
            RawElement.Single => new Complex(accessor!.ReadSingle(at), 0),
            RawElement.Double => new Complex(accessor!.ReadDouble(at), 0),
            _ => new Complex(accessor!.ReadDouble(at), accessor.ReadDouble(at + 8)),
        };
        return absolute ? new Complex(Math.Abs(value.Real), 0) : value;
    }

    public unsafe void ReadReal(int start, Span<double> destination)
    {
        CheckRange(start, destination.Length);
        if (destination.IsEmpty)
        {
            return;
        }

        Interlocked.Add(ref reads[0], destination.Length);
        var handle = accessor!.SafeMemoryMappedViewHandle;
        byte* pointer = null;
        handle.AcquirePointer(ref pointer);
        try
        {
            var at = pointer + accessor.PointerOffset + first + (start * stride);
            for (var i = 0; i < destination.Length; i++, at += stride)
            {
                var value = element == RawElement.Single ? Unsafe.ReadUnaligned<float>(at) : Unsafe.ReadUnaligned<double>(at);
                destination[i] = absolute ? Math.Abs(value) : value;
            }
        }
        finally
        {
            handle.ReleasePointer();
        }
    }

    public unsafe void ReadComplex(int start, Span<Complex> destination)
    {
        if (element != RawElement.Complex)
        {
            IVectorStorage.ReadComplexByValue(this, start, destination);
            return;
        }

        CheckRange(start, destination.Length);
        if (destination.IsEmpty)
        {
            return;
        }

        Interlocked.Add(ref reads[0], destination.Length);
        var handle = accessor!.SafeMemoryMappedViewHandle;
        byte* pointer = null;
        handle.AcquirePointer(ref pointer);
        try
        {
            var at = pointer + accessor.PointerOffset + first + (start * stride);
            for (var i = 0; i < destination.Length; i++, at += stride)
            {
                destination[i] = new Complex(Unsafe.ReadUnaligned<double>(at), Unsafe.ReadUnaligned<double>(at + 8));
            }
        }
        finally
        {
            handle.ReleasePointer();
        }
    }

    private void CheckRange(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, length - count);
    }
}

internal sealed class ArrayStorage(Complex[] values, bool complex) : IVectorStorage
{
    public int Length => values.Length;

    public bool IsComplex => complex;

    public double GetReal(int index) => values[index].Real;

    public Complex GetComplex(int index) => values[index];

    public void ReadReal(int start, Span<double> destination)
    {
        var source = values.AsSpan(start, destination.Length);
        for (var i = 0; i < source.Length; i++)
        {
            destination[i] = source[i].Real;
        }
    }

    public void ReadComplex(int start, Span<Complex> destination) => values.AsSpan(start, destination.Length).CopyTo(destination);
}

/// <summary>The quotient of two vectors; 0 where the divisor is 0.</summary>
internal sealed class RatioStorage(IVectorStorage dividend, IVectorStorage divisor) : IVectorStorage
{
    public int Length => dividend.Length;

    public bool IsComplex => false;

    public double GetReal(int index) => divisor.GetReal(index) is var by && by == 0 ? 0 : dividend.GetReal(index) / by;

    public Complex GetComplex(int index) => GetReal(index);
}

/// <summary>A real vector less a number.</summary>
internal sealed class ShiftedStorage(IVectorStorage values, double by) : IVectorStorage
{
    public int Length => values.Length;

    public bool IsComplex => false;

    public double GetReal(int index) => values.GetReal(index) - by;

    public Complex GetComplex(int index) => GetReal(index);

    public void ReadReal(int start, Span<double> destination)
    {
        values.ReadReal(start, destination);
        foreach (ref var value in destination)
        {
            value -= by;
        }
    }
}

internal sealed class Disposables(params IDisposable?[] items) : IDisposable
{
    public void Dispose()
    {
        foreach (var item in items)
        {
            item?.Dispose();
        }
    }
}
