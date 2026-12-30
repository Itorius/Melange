using System.Numerics;

namespace Melange.Results;

/// <summary>The values of several storages after each other, such as those of a vector in each step of a run.</summary>
internal sealed class JoinedStorage : IVectorStorage
{
    private readonly IVectorStorage[] _parts;
    private readonly int[] _starts;

    public JoinedStorage(IEnumerable<IVectorStorage> parts)
    {
        _parts = [.. parts.Where(p => p.Length > 0)];
        _starts = new int[_parts.Length];
        foreach (var (i, part) in _parts.Index())
        {
            _starts[i] = Length;
            Length = checked(Length + part.Length);
        }
    }

    public int Length { get; }

    public bool IsComplex => _parts.Length > 0 && _parts[0].IsComplex;

    public double GetReal(int index)
    {
        var part = PartOf(index);
        return _parts[part].GetReal(index - _starts[part]);
    }

    public Complex GetComplex(int index)
    {
        var part = PartOf(index);
        return _parts[part].GetComplex(index - _starts[part]);
    }

    public void ReadReal(int start, Span<double> destination)
    {
        CheckRange(start, destination.Length);
        while (!destination.IsEmpty)
        {
            var part = PartOf(start);
            var count = Math.Min(destination.Length, _starts[part] + _parts[part].Length - start);
            _parts[part].ReadReal(start - _starts[part], destination[..count]);
            destination = destination[count..];
            start += count;
        }
    }

    public void ReadComplex(int start, Span<Complex> destination)
    {
        CheckRange(start, destination.Length);
        while (!destination.IsEmpty)
        {
            var part = PartOf(start);
            var count = Math.Min(destination.Length, _starts[part] + _parts[part].Length - start);
            _parts[part].ReadComplex(start - _starts[part], destination[..count]);
            destination = destination[count..];
            start += count;
        }
    }

    private int PartOf(int index)
    {
        CheckRange(index, 1);
        var found = Array.BinarySearch(_starts, index);
        return found >= 0 ? found : ~found - 1;
    }

    private void CheckRange(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, Length - count);
    }
}
