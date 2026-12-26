using System.Numerics;
using System.Runtime.InteropServices;

namespace Melange.Results.LTspice;

/// <summary>
/// Follows a <c>.raw</c> file while LTspice writes it (docs/architecture/06-results.md, "Live data"). LTspice writes the
/// header first and then a row per point; the header's number of points is filled in at the end, so the rows are counted
/// from the file's size. Each <see cref="Poll"/> copies the new rows to memory and closes the file again: LTspice must be
/// free to rewrite or replace it.
/// <para>
/// With waveform compression on, the newest points are provisional: LTspice writes them in full and then writes over them
/// with the fewer points it keeps, 1024 at a time. So the end of the file is read again on every look, and a point counts
/// as settled (<see cref="Results.Plot.SettledCount"/>) when two looks saw the same and enough points follow it.
/// </para>
/// </summary>
/// <param name="path">The file, which need not exist yet.</param>
/// <param name="maxBytes">Stop following after this much data (<see cref="IsFull"/>).</param>
/// <param name="maxNewBytes">The most that is read in one look beyond what the last one saw.</param>
/// <remarks>Not thread-safe, but the plots it returned stay as they are and can be read while it goes on.</remarks>
public sealed class LTspiceLiveReader(string path, long maxBytes = LTspiceLiveReader.DefaultMaxBytes, int maxNewBytes = 1 << 26)
{
    /// <summary>512 MB, about 20 million points of 6 vectors.</summary>
    public const long DefaultMaxBytes = 512L << 20;

    /// <summary>How many of the newest points LTspice may still write over, by its compression window.</summary>
    private const int Provisional = 1024;

    private readonly List<int> _starts = [0];
    private LTspiceRawReader.Header? _header;
    private Column[] _columns = [];
    private int _settled;
    private double _first, _last;

    // The rows after the settled ones, as the last look saw them, and room for the next look.
    private byte[] _tail = [], _next = [];
    private int _tailRows;

    /// <summary>The parameter values of a step by its index; none when null, because LTspice only logs them at the end.</summary>
    public Func<int, IReadOnlyDictionary<string, double>>? StepParameters { get; init; }

    /// <summary>What was read so far; null before the first two points.</summary>
    public Plot? Plot { get; private set; }

    /// <summary>The file cannot be followed: it is text, column-major, or has no x axis.</summary>
    public bool IsUnsupported { get; private set; }

    /// <summary>The limit was reached; nothing more is read.</summary>
    public bool IsFull { get; private set; }

    /// <summary>Reads what was added since the last call.</summary>
    /// <returns>Whether there are new or other points, in a new <see cref="Plot"/>.</returns>
    public bool Poll(CancellationToken cancellationToken = default)
    {
        if (IsUnsupported || IsFull)
        {
            return false;
        }

        try
        {
            if ((_header is null && !ReadHeader()) || cancellationToken.IsCancellationRequested || !ReadTail(_header!))
            {
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not there yet, or LTspice has it to itself for a moment.
            return false;
        }

        var points = _settled + _tailRows;
        if (points < 2)
        {
            return false;
        }

        // The steps that start in the tail are found again next time.
        var starts = new List<int>(_starts);
        AddStarts(starts, _tailRows, _first, _last);
        Plot = LTspiceRawReader.PlotOf(_header!, [.. Offsets(_header!).Select((offset, c) => _columns[c].Take(_settled, _tail.AsSpan(offset), _header!.RowSize, _tailRows))], points, _ => Steps(starts, points), _settled);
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

    /// <summary>Reads the rows after the settled ones, and settles those that qualify.</summary>
    /// <returns>Whether anything is different from the last look.</returns>
    private bool ReadTail(LTspiceRawReader.Header header)
    {
        var rowSize = header.RowSize;
        int rows, following;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0))
        {
            // The length first: what LTspice writes over while this reads must not count as followed by enough points.
            var available = ((file.Length - header.DataOffset) / rowSize) - _settled;
            var allowed = (maxBytes / rowSize) - _settled;
            rows = (int)Math.Max(0, Math.Min(Math.Min(available, allowed), _tailRows + Math.Max(1L, maxNewBytes / rowSize)));
            IsFull = available > allowed && rows >= allowed;
            following = (int)Math.Min(available, int.MaxValue);
            if (_next.Length < rows * rowSize)
            {
                _next = new byte[Math.Max(rows * rowSize, (int)Math.Min(_next.Length * 2L, maxBytes))];
            }

            file.Position = header.DataOffset + ((long)_settled * rowSize);
            rows = file.ReadAtLeast(_next.AsSpan(0, rows * rowSize), rows * rowSize, throwOnEndOfStream: false) / rowSize;
        }

        rows = InOrder(header, Written(_next.AsSpan(0, rows * rowSize), rowSize));
        var same = _next.AsSpan(0, rows * rowSize).CommonPrefixLength(_tail.AsSpan(0, _tailRows * rowSize)) / rowSize;
        if (same == rows && rows == _tailRows)
        {
            return false;
        }

        (_tail, _next, _tailRows) = (_next, _tail, rows);
        Settle(header, Math.Min(same, following - Provisional));
        return true;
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

    /// <summary>
    /// The rows up to where time goes back: from there on they are left over from before LTspice wrote over the ones in
    /// front of them, and the row before may be half of each. The start of a step goes back to the first time, though.
    /// </summary>
    private int InOrder(LTspiceRawReader.Header header, int rows)
    {
        if (header.Kind != AnalysisKind.Transient)
        {
            return rows;
        }

        var (first, last) = (_first, _last);
        for (var row = 0; row < rows; row++)
        {
            var x = Scale(_next, row);
            if (_settled + row == 0)
            {
                first = x;
            }
            else if (x < last && !(header.CanHaveSteps && x == first))
            {
                return Math.Max(0, row - 1);
            }

            last = x;
        }

        return rows;
    }

    /// <summary>Moves the first <paramref name="count"/> rows of the tail to the settled ones.</summary>
    private void Settle(LTspiceRawReader.Header header, int count)
    {
        if (count <= 0)
        {
            return;
        }

        foreach (var (offset, c) in Offsets(header).Select((offset, c) => (offset, c)))
        {
            _columns[c].Append(_tail.AsSpan(offset), header.RowSize, _settled, count);
        }

        (_first, _last) = AddStarts(_starts, count, _first, _last);
        _settled += count;
        _tailRows -= count;
        _tail.AsSpan(count * header.RowSize, _tailRows * header.RowSize).CopyTo(_tail);
    }

    /// <summary>Adds the steps that start in the first <paramref name="count"/> rows of the tail.</summary>
    /// <returns>The first and the last x value of all rows until then.</returns>
    private (double First, double Last) AddStarts(List<int> starts, int count, double first, double last)
    {
        for (var row = 0; row < count; row++)
        {
            var x = Scale(_tail, row);
            if (_settled + row == 0)
            {
                first = x;
            }
            else if (_header!.CanHaveSteps && x == first && last != first)
            {
                starts.Add(_settled + row);
            }

            last = x;
        }

        return (first, last);
    }

    private double Scale(byte[] rows, int row) => _columns[0].Value(rows.AsSpan(row * _header!.RowSize));

    /// <summary>Where each variable is in a row.</summary>
    private static IEnumerable<int> Offsets(LTspiceRawReader.Header header)
    {
        var offset = 0;
        for (var c = 0; c < header.Variables.Count; c++)
        {
            yield return offset;
            offset += LTspiceRawReader.SizeOf(header.TypeOf(c));
        }
    }

    private List<StepRange> Steps(List<int> starts, int points) =>
        [.. starts.Select((start, i) => new StepRange(i, start, (i + 1 < starts.Count ? starts[i + 1] : points) - start, StepParameters?.Invoke(i) ?? new Dictionary<string, double>()))];

    /// <summary>The values of one variable. The settled ones only get more.</summary>
    private abstract class Column
    {
        /// <summary>Adds <paramref name="count"/> values, the first at the start of <paramref name="data"/> and the others <paramref name="stride"/> bytes apart.</summary>
        public abstract void Append(ReadOnlySpan<byte> data, int stride, int length, int count);

        /// <summary>
        /// The first <paramref name="length"/> values, which later additions leave alone, and a copy of <paramref name="count"/> more.
        /// </summary>
        public abstract IVectorStorage Take(int length, ReadOnlySpan<byte> data, int stride, int count);

        /// <summary>The (real) value at the start of <paramref name="data"/>.</summary>
        public abstract double Value(ReadOnlySpan<byte> data);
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

            Copy(data, stride, _values.AsSpan(length, count));
        }

        public override IVectorStorage Take(int length, ReadOnlySpan<byte> data, int stride, int count)
        {
            var tail = new T[count];
            Copy(data, stride, tail);
            return new Taken<T>(_values, length, tail, real, complex);
        }

        public override double Value(ReadOnlySpan<byte> data) => real(MemoryMarshal.Read<T>(data));

        private static void Copy(ReadOnlySpan<byte> data, int stride, Span<T> values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = MemoryMarshal.Read<T>(data[(i * stride)..]);
            }
        }
    }

    /// <param name="values">The settled values, and maybe others after them.</param>
    /// <param name="settled">How many are settled.</param>
    /// <param name="tail">The values after those.</param>
    /// <param name="real">Gives the real part.</param>
    /// <param name="complex">Gives the value of a complex variable; null for a real one.</param>
    private sealed class Taken<T>(T[] values, int settled, T[] tail, Func<T, double> real, Func<T, Complex>? complex) : IVectorStorage
    {
        public int Length => settled + tail.Length;

        public bool IsComplex => complex is not null;

        public double GetReal(int index) => real(At(index));

        public Complex GetComplex(int index) => complex is null ? GetReal(index) : complex(At(index));

        public void ReadReal(int start, Span<double> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            var front = Math.Clamp(settled - start, 0, destination.Length);
            Convert(values.AsSpan(Math.Min(start, settled), front), destination);
            Convert(tail.AsSpan(Math.Max(0, start - settled), destination.Length - front), destination[front..]);
        }

        private T At(int index) => index < settled ? values[index] : tail[index - settled];

        private void Convert(ReadOnlySpan<T> source, Span<double> destination)
        {
            for (var i = 0; i < source.Length; i++)
            {
                destination[i] = real(source[i]);
            }
        }
    }
}
