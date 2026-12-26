using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Numerics;
using System.Text;

namespace Melange.Results.LTspice;

/// <summary>
/// Reads LTspice <c>.raw</c> files (docs/architecture/06-results.md). The header is UTF-16LE in
/// current versions and 8-bit text in old ones and with <c>-ascii</c>; data is binary or
/// <c>Values:</c> text. Binary rows hold the first variable as float64 and the rest as float32
/// (all float64 with the <c>double</c> flag); AC data is complex float64 throughout. The
/// <c>fastaccess</c> flag means column-major data. Time values may carry the sign bit as a
/// marker, so the scale's absolute value is used. Steps are found where the scale restarts; a
/// stepped operating point has the swept parameter as its first column, one point per step.
/// Binary data is memory-mapped and read on demand (stepped files read their scale on open to
/// find the steps); text data is parsed on open. The file stays open, shared, until the dataset
/// is disposed; dispose it before the simulator rewrites the file. LTspice fills in the number of points when the run
/// ends, so a file that says it has none but holds data is of a run that was stopped: its complete rows are read.
/// <see cref="LTspiceLiveReader"/> follows a file while it is being written.
/// </summary>
public static class LTspiceRawReader
{
    private const int MaxHeaderBytes = 1 << 20;

    public static Dataset Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var header = ReadHeader(path);
        return header.Binary ? OpenBinary(path, header) : OpenText(path, header);
    }

    /// <summary>Whether the file starts like an LTspice raw file.</summary>
    public static bool CanRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[64];
            var read = stream.Read(buffer);
            var skip = read >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE ? 2 : 0;
            var text = read - skip > 1 && buffer[skip + 1] == 0
                ? Encoding.Unicode.GetString(buffer, skip, (read - skip) & ~1)
                : Encoding.ASCII.GetString(buffer, 0, read);
            return text.StartsWith("Title:", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal sealed record Header(
        string Title,
        string PlotName,
        IReadOnlySet<string> Flags,
        IReadOnlyList<(string Name, string Type)> Variables,
        int Points,
        bool Binary,
        long DataOffset,
        Encoding Encoding)
    {
        public AnalysisKind Kind => KindOf(PlotName);

        public bool IsComplex => Flags.Contains("complex");

        /// <summary>Column-major data, which only exists once a run is complete.</summary>
        public bool IsFastAccess => Flags.Contains("fastaccess");

        /// <summary>Whether the scale going back to its first value starts a new step. Time never does otherwise.</summary>
        public bool CanHaveSteps => Flags.Contains("stepped") || Kind == AnalysisKind.Transient;

        /// <summary>How the values of a column are stored: the scale is float64, the rest float32 unless all are <c>double</c>; AC is complex.</summary>
        public ElementType TypeOf(int column) => IsComplex ? ElementType.Complex : column == 0 || Flags.Contains("double") ? ElementType.Double : ElementType.Single;

        /// <summary>The bytes of one value of every variable.</summary>
        public int RowSize => Enumerable.Range(0, Variables.Count).Sum(c => SizeOf(TypeOf(c)));
    }

    internal static int SizeOf(ElementType type) => type switch
    {
        ElementType.Single => 4,
        ElementType.Double => 8,
        _ => 16,
    };

    internal static Header ReadHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var probe = new byte[4];
        var probed = stream.Read(probe);
        if (probed < 2)
        {
            throw new RawFormatException($"{path} is empty.");
        }

        var bom = probe[0] == 0xFF && probe[1] == 0xFE ? 2 : 0;
        var wide = probed >= bom + 2 && probe[bom + 1] == 0;
        var encoding = wide ? Encoding.Unicode : Encoding.Latin1;
        var unit = wide ? 2 : 1;
        stream.Position = bom;

        // Collect each line's bytes and decode the whole line, so surrogate pairs survive;
        // stop at the data marker, and never read more than MaxHeaderBytes.
        var lines = new List<string>();
        var line = new List<byte>();
        var bytes = new byte[unit];
        while (true)
        {
            if (stream.Position > MaxHeaderBytes || stream.Read(bytes) < unit)
            {
                throw new RawFormatException($"{path}: no 'Binary:' or 'Values:' line found.");
            }

            var isNewline = bytes[0] == (byte)'\n' && (unit == 1 || bytes[1] == 0);
            if (!isNewline)
            {
                line.AddRange(bytes);
                continue;
            }

            var text = encoding.GetString([.. line]).TrimEnd('\r');
            line.Clear();
            if (text is "Binary:" or "Values:")
            {
                return Parse(path, lines, text == "Binary:", stream.Position, encoding);
            }

            lines.Add(text);
        }
    }

    private static Header Parse(string path, List<string> lines, bool binary, long dataOffset, Encoding encoding)
    {
        string Field(string name) =>
            lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) is { } l ? l[(name.Length + 1)..].Trim() : "";

        var variableCount = ParseInt(Field("No. Variables"), "No. Variables");
        // Left blank or 0 until the run ends.
        var unfinished = binary && Field("No. Points").Length == 0 && lines.Any(l => l.StartsWith("No. Points:", StringComparison.OrdinalIgnoreCase));
        var points = unfinished ? 0 : ParseInt(Field("No. Points"), "No. Points");
        var start = lines.FindIndex(l => l.StartsWith("Variables:", StringComparison.OrdinalIgnoreCase));
        if (start < 0 || start + variableCount >= lines.Count + 1)
        {
            throw new RawFormatException($"{path}: the variable list is missing or short.");
        }

        var variables = lines.Skip(start + 1).Take(variableCount)
            .Select(l => l.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries))
            .Select(parts => parts.Length >= 3 ? (parts[1], parts[2]) : throw new RawFormatException($"{path}: bad variable line '{string.Join(' ', parts)}'."))
            .ToList();
        if (variables.Count != variableCount)
        {
            throw new RawFormatException($"{path}: expected {variableCount} variables, found {variables.Count}.");
        }

        var flags = Field("Flags").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => f.ToLowerInvariant()).ToHashSet();
        return new Header(Field("Title"), Field("Plotname"), flags, variables, points, binary, dataOffset, encoding);

        int ParseInt(string text, string name) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0
                ? n
                : throw new RawFormatException($"{path}: '{name}' is missing or invalid.");
    }

    private static AnalysisKind KindOf(string plotName) => plotName.ToLowerInvariant() switch
    {
        var p when p.StartsWith("transient", StringComparison.Ordinal) => AnalysisKind.Transient,
        var p when p.StartsWith("ac", StringComparison.Ordinal) => AnalysisKind.Ac,
        var p when p.StartsWith("dc", StringComparison.Ordinal) => AnalysisKind.Dc,
        var p when p.StartsWith("operating point", StringComparison.Ordinal) => AnalysisKind.OperatingPoint,
        var p when p.StartsWith("noise", StringComparison.Ordinal) => AnalysisKind.Noise,
        var p when p.StartsWith("transfer function", StringComparison.Ordinal) => AnalysisKind.TransferFunction,
        _ => AnalysisKind.Unknown,
    };

    private static VectorKind KindOf((string Name, string Type) variable) => variable.Type.ToLowerInvariant() switch
    {
        "time" => VectorKind.Time,
        "frequency" => VectorKind.Frequency,
        "voltage" => VectorKind.Voltage,
        "device_current" or "current" or "subckt_current" => VectorKind.Current,
        _ => VectorKind.Other,
    };

    private static Dataset OpenBinary(string path, Header header)
    {
        var columns = header.Variables.Count;
        var widths = Enumerable.Range(0, columns).Select(c => SizeOf(header.TypeOf(c))).ToArray();
        var rowSize = header.RowSize;
        var stopped = header.Points == 0 && !header.IsFastAccess && rowSize > 0;
        if (stopped)
        {
            header = header with { Points = CountRows(path, header) };
        }

        var expected = header.DataOffset + ((long)rowSize * header.Points);
        var length = new FileInfo(path).Length;
        if (length < expected)
        {
            throw new RawFormatException($"{path} is cut short: {length} bytes, expected at least {expected}.");
        }

        var fastAccess = header.IsFastAccess;
        var reads = new long[1];
        FileStream? file = null;
        MemoryMappedFile? map = null;
        MemoryMappedViewAccessor? accessor = null;
        try
        {
            if (header.Points > 0)
            {
                // Shared, so the simulator can still replace the file (it is unmapped on Dispose).
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
                accessor = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            }

            var storages = new List<IVectorStorage>();
            long columnStart = 0;
            for (var c = 0; c < columns; c++)
            {
                // Row-major: values are a row apart; column-major (fastaccess): the whole column is contiguous.
                var first = header.DataOffset + (fastAccess ? columnStart : widths.Take(c).Sum());
                var stride = fastAccess ? widths[c] : rowSize;
                storages.Add(new MappedStorage(accessor, header.Points, header.TypeOf(c), first, stride, reads, absolute: c == 0 && header.Kind == AnalysisKind.Transient));
                columnStart += (long)widths[c] * header.Points;
            }

            return Build(path, header, storages, () => Interlocked.Read(ref reads[0]), new Disposables(accessor, map, file), stopped);
        }
        catch
        {
            accessor?.Dispose();
            map?.Dispose();
            file?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The complete rows in a file whose header does not say how many there are. Rows of zeros at the end are space that was
    /// not written yet.
    /// </summary>
    private static int CountRows(string path, Header header)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var row = new byte[header.RowSize];
        var rows = (int)Math.Min((file.Length - header.DataOffset) / row.Length, int.MaxValue);
        for (; rows > 0; rows--)
        {
            file.Position = header.DataOffset + ((rows - 1L) * row.Length);
            file.ReadExactly(row);
            if (row.AsSpan().ContainsAnyExcept((byte)0))
            {
                break;
            }
        }

        return rows;
    }

    private static Dataset OpenText(string path, Header header)
    {
        var complex = header.Flags.Contains("complex");
        var columns = header.Variables.Count;
        var values = new Complex[columns][];
        for (var c = 0; c < columns; c++)
        {
            values[c] = new Complex[header.Points];
        }

        using var stream = File.OpenRead(path);
        stream.Position = header.DataOffset;
        using var reader = new StreamReader(stream, header.Encoding);
        var tokens = reader.ReadToEnd().Split(['\t', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries);

        // Each point: its index, then one value per variable ("re,im" when complex).
        var t = 0;
        for (var p = 0; p < header.Points; p++)
        {
            if (t >= tokens.Length)
            {
                throw new RawFormatException($"{path}: the values stop at point {p} of {header.Points}.");
            }

            t++; // point index
            for (var c = 0; c < columns; c++, t++)
            {
                if (t >= tokens.Length)
                {
                    throw new RawFormatException($"{path}: the values stop at point {p} of {header.Points}.");
                }

                values[c][p] = ParseValue(tokens[t], complex, path);
            }
        }

        var transient = KindOf(header.PlotName) == AnalysisKind.Transient;
        var storages = values.Select((column, c) =>
            (IVectorStorage)new ArrayStorage(c == 0 && transient ? [.. column.Select(v => new Complex(Math.Abs(v.Real), 0))] : column, complex)).ToList();
        return Build(path, header, storages, null, null);
    }

    private static Complex ParseValue(string token, bool complex, string path)
    {
        var parts = token.Split(',');
        if (parts.Length > 2 || (!complex && parts.Length != 1) ||
            !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var re))
        {
            throw new RawFormatException($"{path}: '{token}' is not a value.");
        }

        var im = 0.0;
        if (parts.Length == 2 && !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out im))
        {
            throw new RawFormatException($"{path}: '{token}' is not a complex value.");
        }

        return new Complex(re, im);
    }

    private static Dataset Build(string path, Header header, List<IVectorStorage> storages, Func<long>? reads, IDisposable? resource, bool stopped = false)
    {
        var plot = PlotOf(header, storages, header.Points, scale => header.Flags.Contains("stepped") || (stopped && header.CanHaveSteps) ? FindSteps(scale, header.Points) : null);
        return new Dataset(path, header.Title, [plot], reads, resource);
    }

    /// <summary>The plot of a file's columns.</summary>
    /// <param name="header">The file's header; its number of points is not used.</param>
    /// <param name="storages">The values of every variable.</param>
    /// <param name="points">How many points there are.</param>
    /// <param name="findSteps">Finds the steps along the scale; null when there is one run.</param>
    /// <param name="settled">How many of the points will not change; null for all.</param>
    internal static Plot PlotOf(Header header, IReadOnlyList<IVectorStorage> storages, int points, Func<ResultVector, IReadOnlyList<StepRange>?> findSteps, int? settled = null)
    {
        var kind = header.Kind;
        var vectors = header.Variables.Select((v, i) => kind == AnalysisKind.Noise && i > 0 ? NoiseVector(v, storages[i]) : new ResultVector(v.Name, KindOf(v), storages[i])).ToList();

        // An operating point or transfer function has no x axis: every variable is a result. A
        // stepped one has the swept parameter as its first column ("param"), one point per step.
        var stepped = header.Flags.Contains("stepped");
        var noAxis = kind is AnalysisKind.OperatingPoint or AnalysisKind.TransferFunction;
        var parameterAxis = noAxis && stepped && vectors.Count > 0 && header.Variables[0].Type.Equals("param", StringComparison.OrdinalIgnoreCase);
        var scale = vectors.Count == 0 || (noAxis && !parameterAxis) ? null : vectors[0];
        var results = scale is null ? vectors : vectors.Skip(1).ToList();
        IReadOnlyList<StepRange> steps = parameterAxis
            ? [.. Enumerable.Range(0, points).Select(i => new StepRange(i, i, 1, new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [scale!.Name] = scale[i] }))]
            : (scale is null ? null : findSteps(scale)) ?? [new StepRange(0, 0, points, new Dictionary<string, double>())];
        return new Plot(header.PlotName, kind, scale, results, steps, header.IsComplex, header.Flags.Contains("log"), settled);
    }

    /// <summary>
    /// A vector of a noise analysis: a density, whatever type the file gives it. <c>V(onoise)</c> and what a part adds to it
    /// (<c>V(r1)</c>) are at the output, <c>inoise</c> is in the unit of the input source, and <c>gain</c> is a ratio.
    /// </summary>
    private static ResultVector NoiseVector((string Name, string Type) variable, IVectorStorage storage)
    {
        var unit = variable.Name.Equals("gain", StringComparison.OrdinalIgnoreCase) ? ""
            : variable.Name.StartsWith("I(", StringComparison.OrdinalIgnoreCase) || KindOf(variable) == VectorKind.Current ? "A/√Hz"
            : "V/√Hz";
        return new ResultVector(variable.Name, VectorKind.Other, storage, unit);
    }

    /// <summary>A new step starts wherever the scale goes back to its first value.</summary>
    private static List<StepRange> FindSteps(ResultVector scale, int points)
    {
        var starts = new List<int> { 0 };
        if (points > 0)
        {
            var first = scale[0];
            for (var i = 1; i < points; i++)
            {
                if (scale[i] == first && scale[i - 1] != first)
                {
                    starts.Add(i);
                }
            }
        }

        return [.. starts.Select((start, index) => new StepRange(index, start, (index + 1 < starts.Count ? starts[index + 1] : points) - start, new Dictionary<string, double>()))];
    }

    internal enum ElementType
    {
        Single,
        Double,
        Complex,
    }

    /// <summary>
    /// One column of a memory-mapped binary file: value i is at <c>first + i * stride</c>. Bulk reads
    /// go through the mapped pointer, which is much faster than the accessor's per-value reads.
    /// </summary>
    private sealed class MappedStorage(MemoryMappedViewAccessor? accessor, int length, ElementType element, long first, long stride, long[] reads, bool absolute) : IVectorStorage
    {
        public int Length => length;

        public bool IsComplex => element == ElementType.Complex;

        public double GetReal(int index) => GetComplex(index).Real;

        public Complex GetComplex(int index)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, length);
            Interlocked.Increment(ref reads[0]);
            var at = first + (index * stride);
            var value = element switch
            {
                ElementType.Single => new Complex(accessor!.ReadSingle(at), 0),
                ElementType.Double => new Complex(accessor!.ReadDouble(at), 0),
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
                    var value = element == ElementType.Single ? Unsafe.ReadUnaligned<float>(at) : Unsafe.ReadUnaligned<double>(at);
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
            if (element != ElementType.Complex)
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

    private sealed class ArrayStorage(Complex[] values, bool complex) : IVectorStorage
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

    private sealed class Disposables(params IDisposable?[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
            {
                item?.Dispose();
            }
        }
    }
}
