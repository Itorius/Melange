using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Results.Ngspice;

/// <summary>
/// Reads ngspice's raw files, binary (<c>Binary:</c>, all float64) and text (<c>Values:</c>), real and complex. A file can hold
/// several plots after each other. Vectors get the names LTspice uses, so the rest of Melange knows one set of names: node
/// <c>x1.x2.out</c> is <c>V(x1:x2:out)</c>, and the current of <c>l.x1.l1</c> is <c>I(x1:l1)</c>. The 0 V sources with which Melange
/// measures the currents of other parts (<c>vmelange_i_r1</c>) become the currents of those parts, and their nodes are left
/// out, as are nodes inside devices (<c>q1#base</c>). Binary data is memory-mapped and read on demand; dispose the dataset to
/// release the file. ngspice fills in the number of points when the run ends, so what a stopped run wrote is counted.
/// <see cref="NgspiceLiveReader"/> follows a file while it is being written. Checked with ngspice 42 and 47.
/// </summary>
public static partial class NgspiceRawReader
{
    private const int MaxHeaderBytes = 1 << 24;
    private const int ProbeBytes = 4096;

    /// <summary>Starts the names of what Melange adds to a netlist for itself.</summary>
    private const string AddedPrefix = "melange_";

    /// <param name="path">The file.</param>
    /// <param name="sweep">What a DC sweep swept (<c>V1</c>), which the file does not say; null when not known.</param>
    /// <param name="stepParameters">The parameter values of each step, from 0, when the file has the steps Melange ran one by one.</param>
    /// <param name="savedFrom">
    /// The time from which a transient was saved. ngspice's times go on from there; as in LTspice, those of the dataset start at 0.
    /// </param>
    public static Dataset Open(string path, string? sweep = null, Func<int, IReadOnlyDictionary<string, double>>? stepParameters = null, double savedFrom = 0)
    {
        ArgumentNullException.ThrowIfNull(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        MemoryMappedFile? map = null;
        MemoryMappedViewAccessor? accessor = null;
        try
        {
            var reads = new long[1];
            var plots = new List<Plot>();
            var steps = new List<int?>();
            var title = "";
            while (ReadHeader(path, file) is { } header)
            {
                var step = StepTitle().Match(header.Title);
                title = plots.Count == 0 ? header.Title[..(step.Success ? step.Index : header.Title.Length)] : title;
                steps.Add(step.Success && int.TryParse(step.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number - 1 : null);
                List<IVectorStorage> storages;
                if (!header.IsBinary)
                {
                    storages = ReadText(path, file, header);
                }
                else
                {
                    var width = RawStorage.SizeOf(header.Element);
                    var start = file.Position;
                    var stopped = header.Points == 0 && header.Variables.Count > 0;
                    if (stopped)
                    {
                        header = header with { Points = CountRows(file, header, width) };
                    }

                    var length = (long)width * header.Variables.Count * header.Points;
                    if (file.Length < start + length)
                    {
                        throw new RawFormatException($"{path} is cut short: {file.Length} bytes, expected at least {start + length}.");
                    }

                    if (length > 0 && accessor is null)
                    {
                        map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
                        accessor = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                    }

                    storages = [.. Enumerable.Range(0, header.Variables.Count).Select(c =>
                        (IVectorStorage)new MappedStorage(accessor, header.Points, header.Element, start + (c * width), (long)width * header.Variables.Count, reads, absolute: false))];

                    // Nothing follows the plot of a run that was stopped, except the start of a row.
                    file.Position = stopped ? file.Length : start + length;
                }

                var plot = PlotOf(header, storages, sweep, savedFrom);
                plots.Add(plot);
                if (plot.Kind == AnalysisKind.SParameters && SParameterVectors.NoiseOf([.. header.Variables.Select(v => v.Name)], storages, plot) is { } noise)
                {
                    plots.Add(noise);
                    steps.Add(steps[^1]);
                }
            }

            if (plots.Count == 0)
            {
                throw new RawFormatException($"{path} has no results.");
            }

            if (steps.TrueForAll(s => s is not null))
            {
                plots = Join(path, [.. plots.Zip(steps, (p, s) => (p, s!.Value))], stepParameters);
            }

            // The totals of a noise analysis follow from its densities, which come first.
            if (plots.Exists(p => p is { Kind: AnalysisKind.Noise, Scale: not null }))
            {
                plots.RemoveAll(p => p is { Kind: AnalysisKind.Noise, Scale: null });
            }

            return new Dataset(path, title, plots, () => Interlocked.Read(ref reads[0]), new Disposables(accessor, map, file));
        }
        catch
        {
            accessor?.Dispose();
            map?.Dispose();
            file.Dispose();
            throw;
        }
    }

    /// <summary>Whether the file starts like one ngspice wrote. LTspice's have lines of their own, or are not 8-bit text.</summary>
    public static bool CanRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[ProbeBytes];
            var text = Encoding.Latin1.GetString(buffer, 0, stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
            if (!text.StartsWith("Title:", StringComparison.Ordinal))
            {
                return false;
            }

            var end = text.IndexOf("\nVariables:", StringComparison.Ordinal);
            var head = end < 0 ? text : text[..end];
            return Command().Match(head) is { Success: true } command
                ? command.Groups[1].Value.StartsWith("ngspice", StringComparison.OrdinalIgnoreCase)
                : end >= 0 && !head.Contains("\nOffset:", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Makes the plots of the steps into stepped plots. A step that failed is not in the file; it is there without points, so
    /// that the others keep their numbers.
    /// </summary>
    private static List<Plot> Join(string path, List<(Plot Plot, int Step)> plots, Func<int, IReadOnlyDictionary<string, double>>? stepParameters)
    {
        var count = plots.Max(p => p.Step) + 1;
        var none = new Dictionary<string, double>();
        var parameters = Enumerable.Range(0, count).Select(i => stepParameters?.Invoke(i) ?? none).ToList();
        return [.. plots.GroupBy(p => (p.Plot.Name, p.Plot.Scale is null)).Select(g => JoinSteps(path, [.. g.OrderBy(p => p.Step)], parameters))];
    }

    /// <summary>Makes one plot of the plots of steps.</summary>
    /// <param name="path">The file, for messages.</param>
    /// <param name="parts">The steps that have one, in order.</param>
    /// <param name="parameters">The parameter values of every step, also of those without a plot.</param>
    /// <param name="settledCount">How many points stay as they are, while the run goes on.</param>
    internal static Plot JoinSteps(string path, IReadOnlyList<(Plot Plot, int Step)> parts, IReadOnlyList<IReadOnlyDictionary<string, double>> parameters, int? settledCount = null)
    {
        var first = parts[0].Plot;
        if (parts.Any(p => !p.Plot.Vectors.Select(v => v.Name).SequenceEqual(first.Vectors.Select(v => v.Name))) || parts.DistinctBy(p => p.Step).Count() != parts.Count)
        {
            throw new RawFormatException($"{path}: the steps do not have the same signals.");
        }

        var steps = new List<StepRange>(parameters.Count);
        var next = 0;
        var start = 0;
        for (var i = 0; i < parameters.Count; i++)
        {
            var points = next < parts.Count && parts[next].Step == i ? parts[next++].Plot.PointCount : 0;
            steps.Add(new StepRange(i, start, points, parameters[i]));
            start = checked(start + points);
        }

        // As in LTspice, steps of an operating point or a transfer function are points over the stepped value; of several, the one that changes in each step.
        var scale = first.Scale is { } axis ? new ResultVector(axis.Name, axis.Kind, new JoinedStorage(parts.Select(p => p.Plot.Scale!.Storage)))
            : parameters.Count > 1 && parameters[0].Count > 0 && parameters[0].Keys.First() is var name && first.Kind is AnalysisKind.OperatingPoint or AnalysisKind.TransferFunction
                ? new ResultVector(name, VectorKind.Other, new ArrayStorage([.. parts.Select(p => new Complex(parameters[p.Step][name], 0))], complex: false))
            : null;
        var vectors = first.Vectors.Select((v, i) => new ResultVector(v.Name, v.Kind, new JoinedStorage(parts.Select(p => p.Plot.Vectors[i].Storage)), v.Unit));
        return new Plot(first.Name, first.Kind, scale, [.. vectors], steps, first.IsComplex, first.IsLogScale, settledCount);
    }

    internal sealed record Header(string Title, string PlotName, bool IsComplex, IReadOnlyList<(string Name, string Type, bool IsLog)> Variables, int Points, bool IsBinary)
    {
        public RawElement Element => IsComplex ? RawElement.Complex : RawElement.Double;
    }

    /// <summary>Reads the header at the file's position and stops after it; null at the end of the file.</summary>
    internal static Header? ReadHeader(string path, FileStream file)
    {
        string title = "", plotName = "", flags = "";
        int? variableCount = null, points = null;
        var variables = new List<(string, string, bool)>();
        var start = file.Position;
        var any = false;
        while (ReadLine(file) is { } line)
        {
            if (file.Position - start > MaxHeaderBytes)
            {
                throw new RawFormatException($"{path}: the header does not end.");
            }

            if (line.Length == 0)
            {
                continue;
            }

            if (!any && !line.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
            {
                throw new RawFormatException($"{path}: '{(line.Length > 40 ? line[..40] : line)}' is not the start of a plot.");
            }

            any = true;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var value = colon < 0 ? "" : line[(colon + 1)..].Trim();
            switch (colon < 0 ? "" : line[..colon].ToLowerInvariant())
            {
                case "title":
                    title = value;
                    break;
                case "plotname":
                    plotName = value;
                    break;
                case "flags":
                    flags = value.ToLowerInvariant();
                    break;
                case "no. variables":
                    variableCount = Count(value, "No. Variables");
                    break;
                case "no. points":
                    // Blank or 0 until the run ends.
                    points = value.Length == 0 ? 0 : Count(value, "No. Points");
                    break;
                case "variables":
                    ReadVariables();
                    break;
                case "binary" or "values":
                    // An operating point of digital nets alone has no variables, but still a point.
                    if ((variables.Count == 0 && !(variableCount == 0 && IsOperatingPoint(plotName))) || points is null)
                    {
                        throw new RawFormatException($"{path}: the header is not complete.");
                    }

                    return new Header(title, plotName, flags.Split(' ').Contains("complex"), variables, points.Value, line.StartsWith('B') || line.StartsWith('b'));
            }
        }

        return any ? throw new RawFormatException($"{path}: no 'Binary:' or 'Values:' line found.") : null;

        void ReadVariables()
        {
            for (var i = 0; i < variableCount; i++)
            {
                var words = ReadLine(file)?.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (words is not { Length: >= 3 })
                {
                    throw new RawFormatException($"{path}: the variable list is missing or short.");
                }

                // The number, the name, the type, and settings such as grid=3, which is a logarithmic axis.
                variables.Add((words[1], words[2], words.Skip(3).Contains("grid=3")));
            }
        }

        int Count(string text, string name) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new RawFormatException($"{path}: '{name}' is missing or invalid.");
    }

    /// <summary>The next line without its line break; null at the end of the file.</summary>
    private static string? ReadLine(FileStream file)
    {
        var bytes = new List<byte>();
        int next;
        while ((next = file.ReadByte()) >= 0 && next != '\n')
        {
            bytes.Add((byte)next);
            if (bytes.Count > MaxHeaderBytes)
            {
                throw new RawFormatException($"{file.Name}: a line does not end.");
            }
        }

        return next < 0 && bytes.Count == 0 ? null : Encoding.Latin1.GetString([.. bytes]).TrimEnd('\r');
    }

    /// <summary>The complete rows up to the end of the file. Rows of zeros at the end are space that was not written yet.</summary>
    private static int CountRows(FileStream file, Header header, int width)
    {
        var start = file.Position;
        var row = new byte[width * header.Variables.Count];
        var rows = (int)Math.Min((file.Length - start) / row.Length, int.MaxValue);
        for (; rows > 0; rows--)
        {
            file.Position = start + ((rows - 1L) * row.Length);
            file.ReadExactly(row);
            if (row.AsSpan().ContainsAnyExcept((byte)0))
            {
                break;
            }
        }

        return rows;
    }

    /// <summary>Each point is its number and then a value per variable, <c>re,im</c> when complex.</summary>
    private static List<IVectorStorage> ReadText(string path, FileStream file, Header header)
    {
        var columns = header.Variables.Select(_ => new List<Complex>()).ToList();
        var words = new Queue<string>();
        for (var p = 0; header.Points == 0 || p < header.Points; p++)
        {
            var at = file.Position;
            if (Next() is not { } number)
            {
                break;
            }

            if (header.Points == 0 && number.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
            {
                file.Position = at;
                break;
            }

            foreach (var column in columns)
            {
                column.Add(Value(Next() ?? throw new RawFormatException($"{path}: the values stop at point {p}.")));
            }
        }

        return columns[0].Count < header.Points
            ? throw new RawFormatException($"{path}: the values stop at point {columns[0].Count} of {header.Points}.")
            : [.. columns.Select(c => new ArrayStorage([.. c], header.IsComplex))];

        string? Next()
        {
            while (words.Count == 0)
            {
                if (ReadLine(file) is not { } line)
                {
                    return null;
                }

                foreach (var word in line.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries))
                {
                    words.Enqueue(word);
                }
            }

            return words.Dequeue();
        }

        Complex Value(string word)
        {
            var parts = word.Split(',');
            var im = 0.0;
            return parts.Length <= (header.IsComplex ? 2 : 1) && Number(parts[0], out var re) && (parts.Length == 1 || Number(parts[1], out im))
                ? new Complex(re, im)
                : throw new RawFormatException($"{path}: '{word}' is not a value.");
        }

        // C writes inf and nan its own way.
        static bool Number(string text, out double number)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                return true;
            }

            number = text.TrimStart('-', '+').ToLowerInvariant() switch
            {
                "inf" => text[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity,
                "nan" => double.NaN,
                _ => 0,
            };
            return !double.IsFinite(number);
        }
    }

    private static bool IsOperatingPoint(string plotName) => plotName.StartsWith("operating point", StringComparison.OrdinalIgnoreCase);

    internal static Plot PlotOf(Header header, List<IVectorStorage> storages, string? sweep, double savedFrom)
    {
        var name = header.PlotName.ToLowerInvariant();
        var kind = name switch
        {
            _ when name.StartsWith("transient", StringComparison.Ordinal) => AnalysisKind.Transient,
            _ when name.StartsWith("ac", StringComparison.Ordinal) => AnalysisKind.Ac,
            _ when name.StartsWith("dc", StringComparison.Ordinal) => AnalysisKind.Dc,
            _ when IsOperatingPoint(name) => AnalysisKind.OperatingPoint,
            _ when name.StartsWith("noise", StringComparison.Ordinal) || name.StartsWith("integrated noise", StringComparison.Ordinal) => AnalysisKind.Noise,
            _ when name.StartsWith("transfer function", StringComparison.Ordinal) => AnalysisKind.TransferFunction,
            _ when name.StartsWith("sp analysis", StringComparison.Ordinal) => AnalysisKind.SParameters,
            _ => AnalysisKind.Unknown,
        };
        var hasScale = kind is not (AnalysisKind.OperatingPoint or AnalysisKind.TransferFunction) && !name.StartsWith("integrated", StringComparison.Ordinal);
        var parts = kind == AnalysisKind.Noise ? NoiseParts(header.Variables.Select(v => v.Name)) : [];
        var vectors = kind == AnalysisKind.TransferFunction ? TransferFunctionVectors.Of([.. header.Variables.Select(v => v.Name)], storages) : [];
        ResultVector? scale = null;
        for (var i = 0; kind != AnalysisKind.TransferFunction && i < storages.Count; i++)
        {
            var (variable, type, _) = header.Variables[i];
            if (i == 0 && hasScale)
            {
                scale = new ResultVector(ScaleName(variable, sweep), KindOf(type), kind == AnalysisKind.Transient && savedFrom != 0 ? new ShiftedStorage(storages[i], savedFrom) : storages[i]);
            }
            else if (kind == AnalysisKind.SParameters)
            {
                if (SParameterVectors.Of(variable, storages[i]) is { } parameter)
                {
                    vectors.Add(parameter);
                }
            }
            else if (kind == AnalysisKind.Noise)
            {
                if (NoiseName(variable, type, parts) is not { } noise)
                {
                    continue;
                }

                vectors.Add(new ResultVector(noise, VectorKind.Other, storages[i],
                    (type.StartsWith("current", StringComparison.OrdinalIgnoreCase) ? "A" : "V") + (hasScale ? "/√Hz" : "")));
            }
            else if (NameOf(variable) is { } shown)
            {
                // A part with a branch current of its own can have an ammeter too, which also has the current of what is in parallel.
                var same = vectors.FindIndex(v => v.Name.Equals(shown, StringComparison.OrdinalIgnoreCase));
                if (same < 0)
                {
                    vectors.Add(new ResultVector(shown, KindOf(type), storages[i]));
                }
                else if (variable.Contains("v" + AddedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    vectors[same] = new ResultVector(shown, KindOf(type), storages[i]);
                }
            }
        }

        // ngspice gives the noise at the input and not the gain it divides by.
        if (kind == AnalysisKind.Noise && scale is not null && vectors.Find(v => v.Name == "V(onoise)") is { } output && vectors.Find(v => v.Name is "V(inoise)" or "I(inoise)") is { } input)
        {
            vectors.Add(new ResultVector("gain", VectorKind.Other, new RatioStorage(output.Storage, input.Storage), ""));
        }

        return new Plot(header.PlotName, kind, scale, vectors, [new StepRange(0, 0, header.Points, new Dictionary<string, double>())], header.IsComplex, header.Variables.Count > 0 && header.Variables[0].IsLog);
    }

    private static VectorKind KindOf(string type) => type.ToLowerInvariant() switch
    {
        "time" => VectorKind.Time,
        "frequency" => VectorKind.Frequency,
        "voltage" => VectorKind.Voltage,
        "current" => VectorKind.Current,
        _ => VectorKind.Other,
    };

    /// <summary>ngspice calls the axis of a DC sweep <c>v-sweep</c>, <c>i-sweep</c> or <c>temp-sweep</c>.</summary>
    private static string ScaleName(string name, string? sweep)
    {
        var inner = Inner(name) ?? name;
        return !inner.EndsWith("-sweep", StringComparison.OrdinalIgnoreCase) ? inner : sweep ?? inner;
    }

    /// <summary>The name to show for a node or a current; null for what is not part of the user's circuit.</summary>
    internal static string? NameOf(string name)
    {
        if (name.EndsWith("#branch", StringComparison.OrdinalIgnoreCase))
        {
            return CurrentName(name[..^"#branch".Length]);
        }

        var inner = Inner(name);
        if (inner is not null && name[0] is 'i' or 'I')
        {
            return Parameter().Match(inner) is { Success: true } device ? ParameterName(device) : CurrentName(inner);
        }

        if (Parameter().Match(inner ?? name) is { Success: true } match)
        {
            return ParameterName(match);
        }

        var node = inner ?? name;
        return node.Contains('#', StringComparison.Ordinal) || node[(node.LastIndexOf('.') + 1)..].StartsWith(AddedPrefix, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"V({node.Replace('.', ':')})";
    }

    /// <summary><c>i(@r1[i])</c> is I(r1), and <c>i(@m1[id])</c> is Id(m1); other values keep ngspice's name.</summary>
    private static string ParameterName(Match match)
    {
        var parameter = match.Groups["parameter"].Value.ToLowerInvariant();
        return parameter is "i" or "current" ? $"I({DeviceName(match.Groups["device"].Value)})"
            : parameter is "id" or "ig" or "is" or "ib" or "ic" or "ie" ? $"I{parameter[1]}({DeviceName(match.Groups["device"].Value)})"
            : match.Value;
    }

    private static string? CurrentName(string device)
    {
        var path = DeviceName(device);
        var last = path.LastIndexOf(':') + 1;
        if (Ammeter().Match(path[last..]) is { Success: true } ammeter)
        {
            var kind = ammeter.Groups["kind"].Value.ToLowerInvariant();
            var part = ammeter.Groups["part"].Value;
            return $"I{kind[1..]}({path[..last]}{(kind == "ix" ? PinOf().Replace(part, ":", 1) : part)})";
        }

        // A code model (A) has no current; some versions write a column of zeros for it.
        return path[last..].Contains(AddedPrefix, StringComparison.OrdinalIgnoreCase) || path[last..].StartsWith('a') || path[last..].StartsWith('A') ? null : $"I({path})";
    }

    /// <summary><c>r.x1.x2.r1</c>, a part inside blocks, is <c>x1:x2:r1</c>.</summary>
    private static string DeviceName(string device)
    {
        var path = device.Split('.');
        return string.Join(':', path.Length > 2 && path[0].Length == 1 && path[^1].StartsWith(path[0], StringComparison.OrdinalIgnoreCase) ? path.Skip(1) : path);
    }

    private static string? Inner(string name) =>
        name.Length > 3 && name[1] == '(' && name[^1] == ')' && name[0] is 'v' or 'V' or 'i' or 'I' ? name[2..^1] : null;

    private const string OutputNoise = "onoise_";
    private const string Spectrum = "onoise_spectrum";

    /// <summary>The parts in the results of a noise analysis: the names other names go on after, as <c>onoise_r1_thermal</c> does after <c>onoise_r1</c>.</summary>
    private static List<string> NoiseParts(IEnumerable<string> names)
    {
        var all = names.Where(n => n.StartsWith(OutputNoise, StringComparison.OrdinalIgnoreCase) && !n.Equals(Spectrum, StringComparison.OrdinalIgnoreCase)).Select(n => n[OutputNoise.Length..]).ToList();
        return [.. all.Where(n => all.Exists(o => o.StartsWith(n + "_", StringComparison.OrdinalIgnoreCase))).OrderByDescending(n => n.Length)];
    }

    /// <summary>
    /// LTspice's names: <c>V(onoise)</c>, <c>V(inoise)</c> or <c>I(inoise)</c>, <c>V(q1)</c> for what a part adds, and <c>V(q1.rc)</c> for one
    /// source inside it. Null for the sources inside a resistor, which LTspice does not tell apart.
    /// </summary>
    private static string? NoiseName(string name, string type, List<string> parts)
    {
        if (name.Equals(Spectrum, StringComparison.OrdinalIgnoreCase))
        {
            return "V(onoise)";
        }

        if (name.Equals("inoise_spectrum", StringComparison.OrdinalIgnoreCase))
        {
            return type.StartsWith("current", StringComparison.OrdinalIgnoreCase) ? "I(inoise)" : "V(inoise)";
        }

        if (!name.StartsWith(OutputNoise, StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        var path = name[OutputNoise.Length..];
        if (parts.Contains(path) || parts.Find(p => path.StartsWith(p + "_", StringComparison.OrdinalIgnoreCase)) is not { } part)
        {
            return $"V({DeviceName(path)})";
        }

        var source = path[(part.Length + 1)..];
        return char.ToLowerInvariant(part[0]) switch
        {
            'r' => null,
            'q' => $"V({DeviceName(part)}.{TransistorSource(source)})",
            _ => $"V({DeviceName(part)}.{source})",
        };

        // The shot noise of the currents, and the flicker noise of the base current.
        static string TransistorSource(string source) => source.ToLowerInvariant() switch
        {
            "ic" => "sic",
            "ib" => "sib",
            "1overf" => "fib",
            _ => source,
        };
    }

    /// <summary>How the title of a step's netlist ends (<c>NgspiceSteps</c>).</summary>
    [GeneratedRegex(@"\s*\(step (\d+) of \d+\)\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StepTitle();

    [GeneratedRegex(@"^Command:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Command();

    [GeneratedRegex(@"\A@(?<device>[^\[\]]+)\[(?<parameter>\w+)\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"\Avmelange_(?<kind>i[a-z]?)_(?<part>.+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ammeter();

    /// <summary>What is between a block's name and its pin's in the name of an ammeter.</summary>
    [GeneratedRegex("__", RegexOptions.CultureInvariant)]
    private static partial Regex PinOf();
}
