using System.Numerics;
using System.Runtime.InteropServices;

namespace Melange.Results.Ngspice;

/// <summary>
/// Follows a binary raw file while ngspice writes it. ngspice writes the header first and then a row per point, in blocks of a
/// few KB, and never changes a row; it fills in the number of points when the plot is complete, before it writes another one
/// after it. Each <see cref="Poll"/> copies the new rows to memory and closes the file again.
/// </summary>
/// <param name="path">The file, which need not exist yet.</param>
/// <param name="sweep">What a DC sweep sweeps, which the file does not say.</param>
/// <param name="savedFrom">The time from which a transient is saved, as for <see cref="NgspiceRawReader.Open"/>.</param>
/// <param name="maxBytes">Stop following after this much data (<see cref="IsFull"/>).</param>
/// <param name="maxNewBytes">The most that is read in one look.</param>
public sealed class NgspiceLiveReader(string path, string? sweep = null, double savedFrom = 0, long maxBytes = NgspiceLiveReader.DefaultMaxBytes, int maxNewBytes = 1 << 26) : ILiveResults
{
    /// <summary>512 MB, about 10 million points of 6 vectors.</summary>
    public const long DefaultMaxBytes = 512L << 20;

    // The values of each variable, real and imaginary parts after each other when complex. What was read only gets more.
    private double[][] _columns = [];
    private double[] _rows = [];
    private int _count;

    /// <inheritdoc/>
    public Plot? Plot { get; private set; }

    /// <summary>The file cannot be followed: it is text, or has no x axis.</summary>
    public bool IsUnsupported { get; private set; }

    /// <inheritdoc/>
    public bool IsFull { get; private set; }

    /// <summary>Whether the last look read all that was there.</summary>
    public bool IsUpToDate { get; private set; }

    /// <summary>How much data was read.</summary>
    public long Size { get; private set; }

    /// <inheritdoc/>
    public bool Poll(CancellationToken cancellationToken = default)
    {
        if (IsUnsupported || IsFull)
        {
            return false;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // The length first: when what follows this plot is in it already, the header read after it has the number of points.
            var length = file.Length;
            if (NgspiceRawReader.ReadHeader(path, file) is not { } header || !EndsLine(file))
            {
                return false;
            }

            return !cancellationToken.IsCancellationRequested && Read(file, length, header);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RawFormatException)
        {
            // Not there yet, or the header is not written completely.
            return false;
        }
    }

    /// <summary>Whether the file has the line break before its position, and not only the text in front of that.</summary>
    private static bool EndsLine(FileStream file)
    {
        file.Position--;
        return file.ReadByte() == '\n';
    }

    private bool Read(FileStream file, long length, NgspiceRawReader.Header header)
    {
        var width = header.IsComplex ? 2 : 1;
        var perRow = header.Variables.Count * width;
        var rowSize = perRow * sizeof(double);
        var available = header.Points > 0 ? header.Points : (length - file.Position) / rowSize;
        var allowed = maxBytes / rowSize;
        var rows = (int)Math.Min(Math.Min(available, allowed) - _count, Math.Max(1, maxNewBytes / rowSize));
        if (!header.IsBinary || NgspiceRawReader.PlotOf(header, [.. header.Variables.Select(_ => new ArrayStorage([], header.IsComplex))], sweep, savedFrom).Scale is null)
        {
            IsUnsupported = true;
            return false;
        }

        if (rows > 0)
        {
            if (_rows.Length < rows * perRow)
            {
                _rows = new double[rows * perRow];
            }

            file.Position += (long)_count * rowSize;
            var data = _rows.AsSpan(0, rows * perRow);
            rows = file.ReadAtLeast(MemoryMarshal.AsBytes(data), rows * rowSize, throwOnEndOfStream: false) / rowSize;

            // Zeros at the end can be space that was not written yet.
            while (rows > 0 && header.Points == 0 && !data.Slice((rows - 1) * perRow, perRow).ContainsAnyExcept(0.0))
            {
                rows--;
            }
        }

        rows = Math.Max(0, rows);
        IsUpToDate = _count + rows >= available;
        IsFull = available > allowed && _count + rows >= allowed;
        if (rows == 0)
        {
            return false;
        }

        Append(header.Variables.Count, width, rows);
        Size = (long)_count * rowSize;
        if (_count < 2)
        {
            return false;
        }

        Plot = NgspiceRawReader.PlotOf(header with { Points = _count }, [.. _columns.Select(c => new Taken(c, _count, header.IsComplex))], sweep, savedFrom);
        return true;
    }

    private void Append(int variables, int width, int rows)
    {
        if (_columns.Length == 0)
        {
            _columns = [.. Enumerable.Range(0, variables).Select(_ => new double[256 * width])];
        }

        for (var c = 0; c < variables; c++)
        {
            var needed = checked((_count + rows) * width);
            if (needed > _columns[c].Length)
            {
                // A new array: what was taken before keeps reading the old one.
                var grown = new double[Math.Max(needed, (int)Math.Min(_columns[c].Length * 2L, Array.MaxLength))];
                _columns[c].AsSpan(0, _count * width).CopyTo(grown);
                _columns[c] = grown;
            }

            var to = _columns[c].AsSpan(_count * width);
            for (var row = 0; row < rows; row++)
            {
                for (var part = 0; part < width; part++)
                {
                    to[(row * width) + part] = _rows[(((row * variables) + c) * width) + part];
                }
            }
        }

        _count += rows;
    }

    /// <summary>The first <paramref name="length"/> values of a column that later gets more.</summary>
    private sealed class Taken(double[] values, int length, bool complex) : IVectorStorage
    {
        public int Length => length;

        public bool IsComplex => complex;

        public double GetReal(int index) => values[complex ? 2 * Checked(index) : Checked(index)];

        public Complex GetComplex(int index) => complex ? new Complex(values[2 * Checked(index)], values[(2 * index) + 1]) : GetReal(index);

        public void ReadReal(int start, Span<double> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(start, length - destination.Length);
            if (!complex)
            {
                values.AsSpan(start, destination.Length).CopyTo(destination);
                return;
            }

            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = values[2 * (start + i)];
            }
        }

        private int Checked(int index)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, length);
            return index;
        }
    }
}
