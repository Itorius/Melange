using System.Numerics;
using System.Runtime.InteropServices;

namespace Melange.Results.LTspice;

/// <summary>
/// Follows a <c>.raw</c> file while LTspice writes it (docs/architecture/06-results.md, "Live data"). LTspice writes the
/// header first and then a row per point; the header's number of points is filled in at the end, so the rows are counted
/// from the file's size. Each <see cref="Poll"/> copies the new rows to memory and closes the file again: LTspice must be
/// free to rewrite or replace it.
/// </summary>
/// <param name="path">The file, which need not exist yet.</param>
/// <param name="maxBytes">Stop following after this much data (<see cref="IsFull"/>).</param>
/// <remarks>Not thread-safe, but the plots it returned stay as they are and can be read while it goes on.</remarks>
public sealed class LTspiceLiveReader(string path, long maxBytes = LTspiceLiveReader.DefaultMaxBytes)
{
    /// <summary>512 MB, about 20 million points of 6 vectors.</summary>
    public const long DefaultMaxBytes = 512L << 20;

    private const int BufferSize = 1 << 22;

    private readonly List<int> _starts = [0];
    private LTspiceRawReader.Header? _header;
    private Column[] _columns = [];
    private byte[] _buffer = [];
    private int _rows;
    private double _first, _last;

    /// <summary>The parameter values of a step by its index; none when null, because LTspice only logs them at the end.</summary>
    public Func<int, IReadOnlyDictionary<string, double>>? StepParameters { get; init; }

    /// <summary>What was read so far; null before the first two points.</summary>
    public Plot? Plot { get; private set; }

    /// <summary>The file cannot be followed: it is text, column-major, or has no x axis.</summary>
    public bool IsUnsupported { get; private set; }

    /// <summary>The limit was reached; nothing more is read.</summary>
    public bool IsFull { get; private set; }

    /// <summary>Reads what was added since the last call.</summary>
    /// <returns>Whether there are new points, in a new <see cref="Plot"/>.</returns>
    public bool Poll(CancellationToken cancellationToken = default)
    {
        if (IsUnsupported || IsFull)
        {
            return false;
        }

        var before = _rows;
        try
        {
            if (_header is null && !ReadHeader())
            {
                return false;
            }

            ReadRows(_header!, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not there yet, or LTspice has it to itself for a moment. Rows read before that count.
        }

        if (_rows == before || _rows < 2)
        {
            return false;
        }

        Plot = LTspiceRawReader.PlotOf(_header!, [.. _columns.Select(c => c.Take(_rows))], _rows, _ => Steps());
        return true;
    }

    private bool ReadHeader()
    {
        LTspiceRawReader.Header header;
        try
        {
            header = LTspiceRawReader.ReadHeader(path);
        }
        catch (RawFormatException)
        {
            // Not written completely.
            return false;
        }

        if (!header.Binary || header.IsFastAccess || header.Variables.Count == 0 || header.Kind is AnalysisKind.OperatingPoint or AnalysisKind.TransferFunction)
        {
            IsUnsupported = true;
            return false;
        }

        _header = header;
        _columns = [.. header.Variables.Select((_, i) => header.TypeOf(i) switch
        {
            LTspiceRawReader.ElementType.Single => (Column)new Column<float>(v => v, null),
            LTspiceRawReader.ElementType.Double => i == 0 && header.Kind == AnalysisKind.Transient ? new Column<double>(Math.Abs, null) : new Column<double>(v => v, null),
            _ => new Column<Complex>(v => v.Real, v => v),
        })];
        return true;
    }

    private void ReadRows(LTspiceRawReader.Header header, CancellationToken cancellationToken)
    {
        var rowSize = header.RowSize;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        while (!cancellationToken.IsCancellationRequested)
        {
            var available = ((file.Length - header.DataOffset) / rowSize) - _rows;
            if (available <= 0)
            {
                return;
            }

            if ((_rows + 1L) * rowSize > maxBytes)
            {
                IsFull = true;
                return;
            }

            var wanted = (int)Math.Min(Math.Min(available, Math.Max(1, BufferSize / rowSize)), (maxBytes / rowSize) - _rows);
            if (_buffer.Length < wanted * rowSize)
            {
                _buffer = new byte[wanted * rowSize];
            }

            file.Position = header.DataOffset + ((long)_rows * rowSize);
            var bytes = file.ReadAtLeast(_buffer.AsSpan(0, wanted * rowSize), wanted * rowSize, throwOnEndOfStream: false);
            var rows = Written(_buffer.AsSpan(0, bytes / rowSize * rowSize), rowSize);
            if (rows == 0)
            {
                return;
            }

            Append(header, _buffer.AsSpan(0, rows * rowSize), rowSize, rows);
        }
    }

    /// <summary>
    /// The rows that hold data. A row of zeros is the start of a step when another row follows it, else (or when there are
    /// two in a row, which would be the same time twice) space that was not written yet.
    /// </summary>
    private static int Written(ReadOnlySpan<byte> data, int rowSize)
    {
        var written = 0;
        for (var row = 0; row * rowSize < data.Length; row++)
        {
            if (data.Slice(row * rowSize, rowSize).ContainsAnyExcept((byte)0))
            {
                written = row + 1;
            }
            else if (row > written)
            {
                break;
            }
        }

        return written;
    }

    private void Append(LTspiceRawReader.Header header, ReadOnlySpan<byte> data, int rowSize, int rows)
    {
        var offset = 0;
        for (var c = 0; c < _columns.Length; c++)
        {
            _columns[c].Append(data[offset..], rowSize, _rows, rows);
            offset += LTspiceRawReader.SizeOf(header.TypeOf(c));
        }

        var scale = _columns[0].Take(_rows + rows);
        for (var i = _rows; i < _rows + rows; i++)
        {
            var x = scale.GetReal(i);
            if (i == 0)
            {
                _first = x;
            }
            else if (header.CanHaveSteps && x == _first && _last != _first)
            {
                _starts.Add(i);
            }

            _last = x;
        }

        _rows += rows;
    }

    private List<StepRange> Steps() =>
        [.. _starts.Select((start, i) => new StepRange(i, start, (i + 1 < _starts.Count ? _starts[i + 1] : _rows) - start, StepParameters?.Invoke(i) ?? new Dictionary<string, double>()))];

    /// <summary>The values of one variable, which only get more.</summary>
    private abstract class Column
    {
        /// <summary>Adds <paramref name="count"/> values, the first at the start of <paramref name="data"/> and the others <paramref name="stride"/> bytes apart.</summary>
        public abstract void Append(ReadOnlySpan<byte> data, int stride, int length, int count);

        /// <summary>The first <paramref name="length"/> values, which later additions leave alone.</summary>
        public abstract IVectorStorage Take(int length);
    }

    private sealed class Column<T>(Func<T, double> real, Func<T, Complex>? complex) : Column
        where T : unmanaged
    {
        private T[] _values = new T[256];

        public override void Append(ReadOnlySpan<byte> data, int stride, int length, int count)
        {
            if (length + count > _values.Length)
            {
                // A new array: what was taken before keeps reading the old one.
                var grown = new T[Math.Max(length + count, (int)Math.Min(_values.Length * 2L, Array.MaxLength))];
                _values.AsSpan(0, length).CopyTo(grown);
                _values = grown;
            }

            for (var i = 0; i < count; i++)
            {
                _values[length + i] = MemoryMarshal.Read<T>(data[(i * stride)..]);
            }
        }

        public override IVectorStorage Take(int length) => new Taken<T>(_values, length, real, complex);
    }

    private sealed class Taken<T>(T[] values, int length, Func<T, double> real, Func<T, Complex>? complex) : IVectorStorage
    {
        public int Length => length;

        public bool IsComplex => complex is not null;

        public double GetReal(int index) => real(values.AsSpan(0, length)[index]);

        public Complex GetComplex(int index) => complex is null ? GetReal(index) : complex(values.AsSpan(0, length)[index]);

        public void ReadReal(int start, Span<double> destination)
        {
            var source = values.AsSpan(0, length).Slice(start, destination.Length);
            for (var i = 0; i < source.Length; i++)
            {
                destination[i] = real(source[i]);
            }
        }
    }
}
