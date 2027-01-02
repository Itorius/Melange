using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Melange.Results.Digital;

/// <summary>The digital signals of one VCD file, by name.</summary>
/// <param name="Comments">The texts of its <c>$comment</c>s.</param>
/// <param name="Signals">The changes of each signal, in the order of the file, with times in seconds.</param>
public sealed record VcdSection(IReadOnlyList<string> Comments, IReadOnlyDictionary<string, IReadOnlyList<(double Time, LogicState State)>> Signals);

/// <summary>
/// Reads the value change dumps (VCD) that ngspice's <c>eprvcd</c> writes: signals of one bit, whose changes follow their times. Several
/// files after each other are as many sections. Signals with numbers or more bits are left out.
/// </summary>
public static class VcdReader
{
    private const int MaxHeaderTokens = 1 << 20;

    /// <exception cref="RawFormatException">The file is no VCD file.</exception>
    public static IReadOnlyList<VcdSection> Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        return Read(file, path);
    }

    internal static IReadOnlyList<VcdSection> Read(Stream stream, string path)
    {
        var words = new Words(stream);
        var sections = new List<VcdSection>();
        Section? section = null;
        while (words.Next())
        {
            var word = words.Current;
            switch (word[0])
            {
                case (byte)'$' when word.SequenceEqual("$dumpvars"u8) || word.SequenceEqual("$dumpall"u8) || word.SequenceEqual("$dumpon"u8) || word.SequenceEqual("$dumpoff"u8) || word.SequenceEqual("$end"u8):
                    break;
                case (byte)'$':
                    // A header after values is that of the next file.
                    if (section is not { HasEnded: false })
                    {
                        Finish();
                        section = new Section();
                    }

                    ReadHeader(section, Encoding.Latin1.GetString(word));
                    break;
                case (byte)'#' when section is { HasEnded: true }:
                    if (!Utf8Parser.TryParse(word[1..], out long ticks, out var used) || used != word.Length - 1)
                    {
                        throw new RawFormatException($"{path}: '{Encoding.Latin1.GetString(word)}' is not a time.");
                    }

                    section.Time = ticks * section.Tick;
                    break;
                case (byte)'b' or (byte)'B' or (byte)'r' or (byte)'R' when section is { HasEnded: true }:
                    // The name follows after a space.
                    words.Next();
                    break;
                case var c when section is { HasEnded: true } && StateOf(c) is { } state:
                    section.Changes.GetValueOrDefault(Encoding.Latin1.GetString(word[1..]))?.Add((section.Time, state));
                    break;
                default:
                    throw new RawFormatException($"{path}: '{Encoding.Latin1.GetString(word)}' is not part of a VCD file.");
            }
        }

        Finish();
        return sections;

        void ReadHeader(Section section, string keyword)
        {
            var text = new List<string>();
            while (words.Next() && !words.Current.SequenceEqual("$end"u8))
            {
                text.Add(Encoding.Latin1.GetString(words.Current));
                if (text.Count > MaxHeaderTokens)
                {
                    throw new RawFormatException($"{path}: {keyword} does not end.");
                }
            }

            switch (keyword)
            {
                case "$comment":
                    section.Comments.Add(string.Join(' ', text));
                    break;
                case "$timescale":
                    section.Tick = TickOf(string.Concat(text)) ?? throw new RawFormatException($"{path}: '{string.Join(' ', text)}' is not a time scale.");
                    break;
                case "$var" when text is [not "real", "1", var code, var name, ..]:
                    section.Names.Add((name, code));
                    section.Changes.TryAdd(code, []);
                    break;
                case "$enddefinitions":
                    section.HasEnded = true;
                    break;
            }
        }

        void Finish()
        {
            if (section is { HasEnded: true })
            {
                var signals = new Dictionary<string, IReadOnlyList<(double, LogicState)>>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, code) in section.Names)
                {
                    signals.TryAdd(name, section.Changes[code]);
                }

                sections.Add(new VcdSection(section.Comments, signals));
            }
            else if (section is not null)
            {
                throw new RawFormatException($"{path} is cut short.");
            }
        }
    }

    private static LogicState? StateOf(byte value) => value switch
    {
        (byte)'0' => LogicState.Low,
        (byte)'1' => LogicState.High,
        (byte)'x' or (byte)'X' => LogicState.Unknown,
        (byte)'z' or (byte)'Z' => LogicState.HighImpedance,
        _ => null,
    };

    /// <summary><c>10ps</c> in seconds.</summary>
    private static double? TickOf(string text)
    {
        var digits = text.TakeWhile(char.IsAsciiDigit).Count();
        double? unit = text[digits..] switch
        {
            "s" => 1,
            "ms" => 1e3,
            "us" => 1e6,
            "ns" => 1e9,
            "ps" => 1e12,
            "fs" => 1e15,
            _ => null,
        };
        return int.TryParse(text.AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number / unit : null;
    }

    private sealed class Section
    {
        public List<string> Comments { get; } = [];

        public List<(string Name, string Code)> Names { get; } = [];

        public Dictionary<string, List<(double Time, LogicState State)>> Changes { get; } = new(StringComparer.Ordinal);

        public double Tick { get; set; } = 1;

        public double Time { get; set; }

        /// <summary>Whether the header is over and values follow.</summary>
        public bool HasEnded { get; set; }
    }

    /// <summary>The words of a file, which spaces and line breaks separate.</summary>
    private sealed class Words(Stream stream)
    {
        private byte[] _buffer = new byte[1 << 16];
        private int _start;
        private int _end;
        private int _wordStart;
        private int _wordEnd;

        public ReadOnlySpan<byte> Current => _buffer.AsSpan(_wordStart, _wordEnd - _wordStart);

        public bool Next()
        {
            while (true)
            {
                while (_start < _end && _buffer[_start] <= ' ')
                {
                    _start++;
                }

                if (_start < _end || !Fill(_start))
                {
                    break;
                }
            }

            var at = _start;
            while (true)
            {
                while (at < _end && _buffer[at] > ' ')
                {
                    at++;
                }

                var length = at - _start;
                if (at < _end)
                {
                    break;
                }

                var hasMore = Fill(_start);
                at = _start + length;
                if (!hasMore)
                {
                    break;
                }
            }

            (_wordStart, _wordEnd) = (_start, at);
            _start = at;
            return _wordEnd > _wordStart;
        }

        /// <summary>Reads more after what is there from <paramref name="keep"/> on, which goes to the front.</summary>
        private bool Fill(int keep)
        {
            var kept = _end - keep;
            _buffer.AsSpan(keep, kept).CopyTo(_buffer);
            (_start, _end) = (0, kept);
            if (kept == _buffer.Length)
            {
                Array.Resize(ref _buffer, checked(_buffer.Length * 2));
            }

            var read = stream.Read(_buffer, _end, _buffer.Length - _end);
            _end += read;
            return read > 0;
        }
    }
}
